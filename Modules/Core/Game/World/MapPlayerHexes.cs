using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static readonly (uint Level, string Effect, uint Flag, ushort BuffRow)[] MapHexes =
    [
        (Stat.MapPlayerHasLevelXVulnerability, "Vulnerability", Stat.YouAreCursedWithVulnerability, 79),
        (Stat.MapPlayerHasLevelXTemporalChains, "TemporalChains", Stat.YouAreCursedWithTemporalChains, 69),
        (Stat.MapPlayerHasLevelXElementalWeakness, "ElementalWeakness", Stat.YouAreCursedWithElementalWeakness, 70),
        (Stat.MapPlayerHasLevelXEnfeeble, "Enfeeble", Stat.YouAreCursedWithEnfeeble, 76),
        // The Putrid Cloister and The Twilight Temple (unique map mods) curse the player with these too.
        (Stat.MapPlayerHasLevelXFlammability, "Flammability", Stat.YouAreCursedWithFlammability, 71),
        (Stat.MapPlayerHasLevelXFrostbite, "Frostbite", Stat.YouAreCursedWithFrostbite, 72),
        (Stat.MapPlayerHasLevelXConductivity, "Conductivity", Stat.YouAreCursedWithConductivity, 73),
        (Stat.MapPlayerHasLevelXDespair, "Despair", Stat.YouAreCursedWithDespair, 1016),
    ];

    static readonly ConditionalWeakTable<SkillCatalog, ConcurrentDictionary<(string Effect, int Level), (uint, int)[]>> MapHexRows = new();

    static bool HasMapHexes(MapMods? map)
    {
        if (map is null) return false;
        for (int i = 0; i < MapHexes.Length; i++)
            if (map.Get(MapHexes[i].Level) > 0) return true;
        return false;
    }

    static bool IsResistanceRecipientStat(uint key) => key is Stat.BaseResistAllElementsPct
        or Stat.BaseFireDamageResistancePct or Stat.BaseColdDamageResistancePct
        or Stat.BaseLightningDamageResistancePct or Stat.BaseChaosDamageResistancePct;

    static bool HasDivinityCurseImmunity(Player player, double now, IReadOnlyDictionary<uint, int> stats) =>
        UniqueKeystoneStates.TryGetValue(player, out var st) && st.DivinityUntil > now
        && stats.GetValueOrDefault(Stat.GainDivinityMsWhenReachingMaximumDivineCharges) > 0;

    static bool HasTemporaryAuraCurseImmunity(AuraCatalog.Aura aura)
    {
        if (!aura.AffectsSelf || !IsTemporaryAuraEffect(aura.EffectId)) return false;
        foreach (var (stat, value) in TemporaryAuraEffectStats(aura))
            if (stat == Stat.ImmuneToCurses && value != 0) return true;
        return false;
    }

    static bool HasTemporaryAuraCurseImmunity(Player player, IReadOnlyList<AuraCatalog.Aura>? auras = null)
    {
        if (auras is not null)
        {
            for (int i = 0; i < auras.Count; i++)
                if (HasTemporaryAuraCurseImmunity(auras[i])) return true;
            return false;
        }
        foreach (var aura in player.Auras.Values)
            if (HasTemporaryAuraCurseImmunity(aura)) return true;
        if (!player.Pools.ImmuneToAllyBuffAuras)
            foreach (var aura in player.ReceivedAuras.Values)
                if (HasTemporaryAuraCurseImmunity(aura)) return true;
        return false;
    }

    static bool MapHexImmune(Player player, double now, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyList<AuraCatalog.Aura>? auras = null) =>
        player.PlayerLife == 0 || PlayerRejectsCurse(player, now, stats)
        || HasDivinityCurseImmunity(player, now, stats)
        || HasTemporaryAuraCurseImmunity(player, auras);

    static void AddMapHexStats(Player player, MapMods? map, StatMap stats,
        IReadOnlyList<AuraCatalog.Aura>? auras = null, int extraCurseEffect = 0,
        bool includeResistances = false, IReadOnlyDictionary<uint, int>? existingVulnerability = null)
    {
        if (map is null || !HasMapHexes(map)) return;
        int Get(uint key) => stats.GetValueOrDefault(key);
        double now = AreaTime(player);
        if (MapHexImmune(player, now, stats, auras)) return;
        bool HasAura(string effect) => (auras ??= AffectingAuras(player)).Any(a => AuraCatalog.Family(a.EffectId) == effect);

        bool unaffected = Get(Stat.UnaffectedByCurses) != 0 || Get(Stat.VirtualUnaffectedByCurses) != 0
            || Get(Stat.Hexproof) != 0 || Get(Stat.VirtualHexproof) != 0;
        if (Get(Stat.UnaffectedByCursesWhileAffectedByZealotry) != 0)
            unaffected |= HasAura("Zealotry");

        double finalEffect = unaffected ? 0 : Math.Max(0, 1 + Get(Stat.CurseEffectOnSelfPlusPctFinal) / 100.0);
        int selfCurseEffect = Get(Stat.CurseEffectOnSelfPlusPct);
        int temporalCurseEffect = Get(Stat.TemporalChainsEffecivenessPlusPct);
        var catalog = SkillsFor(player);
        var rows = MapHexRows.GetValue(catalog, static _ => new());
        foreach (var (source, name, flag, buffRow) in MapHexes)
        {
            int level = map.Get(source);
            if (level <= 0) continue;
            stats[flag] = 1;
            if (name == "Vulnerability") stats[Stat.CursedByVulnerability] = 1;
            double effect = finalEffect == 0 ? 0
                : Math.Max(0, 1 + (selfCurseEffect + (name == "TemporalChains" ? temporalCurseEffect : 0) + (long)extraCurseEffect) / 100.0)
                    * finalEffect;
            if (effect == 0
                || name == "Vulnerability" && (Get(Stat.VirtualUnaffectedByVulnerability) != 0
                    || Get(Stat.UnaffectedByVulnerabilityWhileAffectedByDetermination) != 0 && HasAura("Determination"))
                || name == "TemporalChains" && (Get(Stat.UnaffectedByTemporalChains) != 0
                    || Get(Stat.VirtualUnaffectedByTemporalChains) != 0
                    || Get(Stat.UnaffectedByTemporalChainsWhileAffectedByHaste) != 0 && HasAura("Haste"))
                || name switch
                {
                    "ElementalWeakness" => Get(Stat.VirtualUnaffectedByElementalWeakness) != 0,
                    "Flammability" => Get(Stat.VirtualUnaffectedByFlammability) != 0,
                    "Frostbite" => Get(Stat.VirtualUnaffectedByFrostbite) != 0,
                    "Conductivity" => Get(Stat.VirtualUnaffectedByConductivity) != 0,
                    "Enfeeble" => Get(Stat.VirtualUnaffectedByEnfeeble) != 0
                        || Get(Stat.UnaffectedByEnfeebleWhileAffectedByGrace) != 0 && HasAura("Grace"),
                    _ => false,
                }) continue;

            var native = rows.GetOrAdd((name, level), static (hex, skills) =>
                [.. skills.EffectStats(skills.EffectRow(hex.Effect), hex.Level)], catalog);
            int againstPlayers = native.FirstOrDefault(row => row.Item1 == Stat.CurseEffectPlusPctFinalVsPlayers).Item2;
            double factor = effect * Math.Max(0, 1 + againstPlayers / 100.0);
            var debuffCurse = ActivePlayerCurseStats(player, buffRow);
            foreach (var (key, value) in native)
            {
                if (!CurseRecipientStats.Contains(key) || !includeResistances && IsResistanceRecipientStat(key)) continue;
                long contribution = (long)(value * factor);
                int existing = 0;
                bool hasExisting = false;
                if (debuffCurse is not null && debuffCurse.TryGetValue(key, out int debuffValue))
                {
                    existing = debuffValue;
                    hasExisting = true;
                }
                // Doedre's Temporal Chains pillar carries its slow in action_speed_-% on buff row 69.
                if (name == "TemporalChains" && key == Stat.TemporalChainsActionSpeedPlusPctFinal
                    && debuffCurse is not null && debuffCurse.TryGetValue(Stat.ActionSpeedMinusPct, out int pillarSlow) && pillarSlow > 0)
                {
                    existing = hasExisting ? Math.Min(existing, -pillarSlow) : -pillarSlow;
                    hasExisting = true;
                }
                if (name == "Vulnerability" && existingVulnerability is not null
                    && existingVulnerability.TryGetValue(key, out int selfValue))
                {
                    existing = hasExisting
                        ? (contribution >= 0 ? Math.Max(existing, selfValue) : Math.Min(existing, selfValue))
                        : selfValue;
                    hasExisting = true;
                }
                if (hasExisting)
                    contribution = contribution >= 0 ? Math.Max(0, contribution - existing) : Math.Min(0, contribution - existing);
                if (contribution != 0)
                    stats[key] = ActorScale.Saturate((long)Get(key) + contribution);
            }
        }
    }

    static readonly ushort[] MapHexBuffRows = [.. MapHexes.Select(static h => h.BuffRow)];

    sealed class MapHexPresentationState
    {
        public GameArea? Area;
        public uint Mask;
        public WeakReference<AreaBuffs.RowChanges>? CheckedRows;
        public long CheckedRowVersion;
        public long CheckedClearVersion;
    }

    static readonly Store<Player, MapHexPresentationState> PresentedMapHexes = new();
    static volatile bool _mapHexesUnloaded;

    internal static IDisposable CleanupMapHexes()
    {
        _mapHexesUnloaded = false;
        return new MapHexCleanup();
    }

    static uint MapHexMask(MapMods? map)
    {
        if (map is null) return 0;
        uint mask = 0;
        for (int i = 0; i < MapHexes.Length; i++)
            if (map.Get(MapHexes[i].Level) > 0) mask |= 1u << i;
        return mask;
    }

    static void ClearMapHexMask(Player player, GameArea area, uint mask)
    {
        for (int i = 0; i < MapHexes.Length; i++)
            if ((mask & (1u << i)) != 0)
                area.Buffs.ClearOwned(player, MapHexes[i].BuffRow, 0);
    }

    static void ClearMapHexState(Player player)
    {
        if (!PresentedMapHexes.TryGetValue(player, out var state)) return;
        lock (state)
        {
            state.Area = null;
            state.Mask = 0;
            state.CheckedRows = null;
        }
    }

    sealed class MapHexCleanup : IDisposable
    {
        int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _mapHexesUnloaded = true;
            foreach (var (player, state) in PresentedMapHexes)
            {
                GameArea? area;
                uint mask;
                lock (state)
                {
                    area = state.Area;
                    mask = state.Mask;
                    state.Area = null;
                    state.Mask = 0;
                    state.CheckedRows = null;
                }
                if (mask != 0 && area is not null)
                    ClearMapHexMask(player, area, mask);
            }
        }
    }

    sealed class StatSumView(IReadOnlyDictionary<uint, int> primary, IReadOnlyDictionary<uint, int> extra)
        : IReadOnlyDictionary<uint, int>
    {
        public int this[uint key] => TryGetValue(key, out int value) ? value : throw new KeyNotFoundException();
        public IEnumerable<uint> Keys => primary.Keys.Union(extra.Keys);
        public IEnumerable<int> Values => Keys.Select(k => this[k]);
        public int Count => Keys.Count();
        public bool ContainsKey(uint key) => primary.ContainsKey(key) || extra.ContainsKey(key);

        public bool TryGetValue(uint key, out int value)
        {
            bool hasPrimary = primary.TryGetValue(key, out int primaryValue);
            bool hasExtra = extra.TryGetValue(key, out int extraValue);
            if (!hasPrimary && !hasExtra)
            {
                value = 0;
                return false;
            }
            value = hasPrimary && hasExtra
                ? ActorScale.Saturate((long)primaryValue + extraValue)
                : hasPrimary ? primaryValue : extraValue;
            return true;
        }

        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator()
        {
            foreach (uint key in Keys)
                yield return new(key, this[key]);
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    static bool HasLinkedPeerCurseImmunity(Player peer, double now, bool handedVirtual)
    {
        if (peer.PlayerLife == 0 || !LinkedPeerFlasks.TryGetValue(peer, out var list)) return false;
        lock (list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var flask = list[i];
                if (now >= flask.Until || !ReferenceEquals(flask.Area, peer.Area)
                    || !LinkPeerPresent(flask.Caster, peer))
                    continue;
                for (int j = 0; j < flask.Stats.Count; j++)
                {
                    var src = flask.Stats[j];
                    if (src.Value != 0 && (src.Stat == Stat.ImmuneToCurses
                        || handedVirtual && src.Stat == Stat.VirtualImmuneToCurses))
                        return true;
                }
            }
            return false;
        }
    }

    [InlineArray(5)]
    struct FlaskSlotBuffer
    {
        InventoryItem? _element0;
    }

    static bool HasMagebloodFlaskCurseImmunity(Player player, InventoryItem flask, ItemCatalog items,
        IReadOnlyDictionary<uint, int> sources, double finalMultiplier, bool handedImmune, bool handedVirtual)
    {
        if (items.ByHash(flask.Item.TypeHash) is not { } type || items.UtilityFlaskOf(type) is not { } utility)
            return false;
        var local = ItemModStats.LocalReadOnly(flask.Item, items.Mods);
        var flaskCharacter = WithFlaskSlotEffect(player, flask.X, flask.Item, sources.GetValueOrDefault);
        double effect = FlaskEffectScaling.Multiplier(flaskCharacter, player.Pools.Level,
            local.GetValueOrDefault(Stat.LocalFlaskEffectPlusPct),
            flaskCharacter(Stat.MagicUtilityFlaskEffectPlusPct), finalMultiplier);
        for (int i = 0; i < utility.Stats.Count; i++)
        {
            var (stat, value) = utility.Stats[i];
            if (!(handedImmune && stat == Stat.ImmuneToCurses || handedVirtual && stat == Stat.VirtualImmuneToCurses))
                continue;
            int scaled = ActorScale.IsInput(stat)
                ? (int)Math.Clamp(Math.Truncate(Math.Round(value * effect, 2)), int.MinValue, int.MaxValue)
                : UtilityFlasks.Scale(value, effect);
            if (scaled != 0) return true;
        }
        foreach (var src in UtilityFlasks.DuringEffectSources(local, effect))
            if (src.Value != 0 && (handedImmune && src.Stat == Stat.ImmuneToCurses
                || handedVirtual && src.Stat == Stat.VirtualImmuneToCurses))
                return true;
        return false;
    }

    static bool HasMagebloodCurseImmunity(Player player, IReadOnlyDictionary<uint, int> sources,
        bool handedImmune, bool handedVirtual)
    {
        if (!handedImmune && !handedVirtual) return false;
        var (left, right) = MagebloodBounds(player, sources);
        if (left == 0 && right == 0) return false;
        var items = ItemsFor(player);
        var bar = ItemsOf(player).Items(PlayerInventories.Flask);
        FlaskSlotBuffer buffer = default;
        Span<InventoryItem?> magic = buffer;
        int count = 0;
        bool overflow = false;
        foreach (var item in bar)
        {
            if (!IsMagicUtilityFlask(item.Item, items)) continue;
            if (count == magic.Length)
            {
                overflow = true;
                break;
            }
            int insert = count;
            while (insert > 0 && magic[insert - 1]!.X > item.X)
            {
                magic[insert] = magic[insert - 1];
                insert--;
            }
            magic[insert] = item;
            count++;
        }
        if (count == 0) return false;
        double finalMultiplier = MapFlaskEffectMultiplier(player);
        if (overflow)
        {
            foreach (var flask in MagebloodFlasks(bar, left, right, items))
                if (HasMagebloodFlaskCurseImmunity(player, flask, items, sources, finalMultiplier,
                        handedImmune, handedVirtual))
                    return true;
            return false;
        }
        int leftClamped = Math.Clamp(left, 0, count);
        int rightStart = count - Math.Clamp(right, 0, count);
        for (int i = 0; i < count; i++)
            if ((i < leftClamped || i >= rightStart)
                && HasMagebloodFlaskCurseImmunity(player, magic[i]!, items, sources, finalMultiplier,
                    handedImmune, handedVirtual))
                return true;
        return false;
    }

    static bool HasItemUtilityFlaskCurseImmunity(Player player, double now, IReadOnlyDictionary<uint, int> sources)
    {
        bool handedImmune = UtilityFlasks.SupportOf(Stat.ImmuneToCurses) != UtilityFlasks.Support.Unsupported;
        bool handedVirtual = UtilityFlasks.SupportOf(Stat.VirtualImmuneToCurses) != UtilityFlasks.Support.Unsupported;
        bool utilityDisabled = sources.GetValueOrDefault(Stat.DisableUtilityFlasks) != 0;
        if (!utilityDisabled && player.UtilityFlaskEffects.Any
            && (player.UtilityFlaskEffects.MaximumStat(Stat.ImmuneToCurses, now) > 0
                || handedVirtual && player.UtilityFlaskEffects.MaximumStat(Stat.VirtualImmuneToCurses, now) > 0))
            return true;
        if (player.FlaskEffects.Any
            && (player.RecoveryFlaskStats.HasStat(player.FlaskEffects, Stat.ImmuneToCurses, now)
                || handedVirtual
                    && player.RecoveryFlaskStats.HasStat(player.FlaskEffects, Stat.VirtualImmuneToCurses, now)))
            return true;
        if (HasLinkedPeerCurseImmunity(player, now, handedVirtual)) return true;
        return !utilityDisabled && HasMagebloodCurseImmunity(player, sources, handedImmune, handedVirtual);
    }

    // Retail 3.30 places active map hexes in the player's Buffs component with source 0, infinite duration (+inf),
    // countdown rate 1.0, and the row's default visual (e.g. Temporal Chains row 69, visual 64). LocalExile leaves
    // CreateObject's Buffs list empty and publishes active player buffs via AreaBuffs (S->C 0x01c1 / 0x01c2).
    static void PresentMapHexesLocked(Player player, AreaBuffs.RowChanges? rows = null)
    {
        if (_mapHexesUnloaded) return;
        var map = MapModsOf(player);
        uint rawMask = MapHexMask(map);
        bool any = rawMask != 0;
        PresentedMapHexes.TryGetValue(player, out var state);
        if (!any)
        {
            if (state is null) return;
            lock (state)
            {
                if (state.Mask == 0)
                {
                    state.Area = null;
                    state.CheckedRows = null;
                    return;
                }
                if (!ReferenceEquals(state.Area, player.Area))
                {
                    state.Area = null;
                    state.Mask = 0;
                    state.CheckedRows = null;
                    return;
                }
            }
        }

        bool immune = !any;
        if (any)
        {
            double now = AreaTime(player);
            if (player.PlayerLife == 0 || player.FlaskGrounds.CurseImmune
                || WitchbaneImmunityActive(player, now) || ElementalWardingImmunityActive(player, now)
                || KiaraImmunityAt(player, now) || HasTemporaryAuraCurseImmunity(player))
            {
                immune = true;
            }
            else
            {
                var baseSources = StatSourceValues(player);
                var sources = baseSources;
                if (GameEvents.Stats.Any
                    && FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame
                    && Volatile.Read(ref frame.Outputs.SubscriberStatsState) is { } subscriberSnapshot
                    && subscriberSnapshot.Revision == GameEvents.Stats.Revision
                    && subscriberSnapshot.Stats.Count > 0)
                {
                    sources = new StatSumView(baseSources, subscriberSnapshot.Stats);
                }
                immune = PlayerRejectsCurse(player, now, sources)
                    || HasDivinityCurseImmunity(player, now, sources)
                    || HasItemUtilityFlaskCurseImmunity(player, now, sources);
            }
        }

        uint desiredMask = immune ? 0 : rawMask;
        long rowVersion = rows?.Version ?? 0;
        long clearVersion = rows?.ClearVersion ?? 0;
        if (rows is not null && state is not null)
        {
            lock (state)
            {
                if (ReferenceEquals(state.Area, player.Area) && state.Mask == desiredMask
                    && state.CheckedRows is { } wr && wr.TryGetTarget(out var tracked)
                    && ReferenceEquals(tracked, rows)
                    && state.CheckedRowVersion == rowVersion
                    && state.CheckedClearVersion == clearVersion)
                    return;
            }
        }

        uint currentMask = player.Area.Buffs.PresentOwnedMask(player, MapHexBuffRows, 0);
        if (currentMask == desiredMask)
        {
            if (desiredMask != 0)
            {
                if (_mapHexesUnloaded)
                {
                    ClearMapHexMask(player, player.Area, desiredMask);
                    return;
                }
                state ??= PresentedMapHexes.GetOrCreateValue(player);
                lock (state)
                {
                    state.Area = player.Area;
                    state.Mask = desiredMask;
                    if (rows is not null)
                    {
                        state.CheckedRows = new WeakReference<AreaBuffs.RowChanges>(rows);
                        state.CheckedRowVersion = rowVersion;
                        state.CheckedClearVersion = clearVersion;
                    }
                    else state.CheckedRows = null;
                }
                if (_mapHexesUnloaded)
                {
                    GameArea? area;
                    uint residual;
                    lock (state)
                    {
                        area = state.Area;
                        residual = state.Mask;
                        state.Area = null;
                        state.Mask = 0;
                        state.CheckedRows = null;
                    }
                    if (residual != 0 && area is not null)
                        ClearMapHexMask(player, area, residual);
                }
            }
            else ClearMapHexState(player);
            return;
        }

        uint presentedMask = 0;
        bool canPublish = ReferenceEquals(player.Frames.Area, player.Area) && player.CanPublishToArea;
        for (int i = 0; i < MapHexes.Length; i++)
        {
            var (_, _, _, buffRow) = MapHexes[i];
            uint bit = 1u << i;
            bool active = (desiredMask & bit) != 0;
            bool has = (currentMask & bit) != 0;
            if (active == has)
            {
                if (has) presentedMask |= bit;
                continue;
            }
            if (active)
            {
                if (!player.Area.Buffs.TrySetForPlayer(player, new(buffRow, 0))) continue;
                presentedMask |= bit;
                if (_mapHexesUnloaded)
                {
                    ClearMapHexMask(player, player.Area, presentedMask);
                    return;
                }
            }
            else
            {
                if (!canPublish)
                {
                    presentedMask |= bit;
                    continue;
                }
                if (!player.Area.Buffs.ClearOwned(player, buffRow, 0))
                    continue;
            }
            player.AuraStatsDirty = true;
        }
        if (presentedMask != 0)
        {
            if (_mapHexesUnloaded)
            {
                ClearMapHexMask(player, player.Area, presentedMask);
                return;
            }
            state ??= PresentedMapHexes.GetOrCreateValue(player);
            lock (state)
            {
                state.Area = player.Area;
                state.Mask = presentedMask;
                if (rows is not null)
                {
                    state.CheckedRows = new WeakReference<AreaBuffs.RowChanges>(rows);
                    state.CheckedRowVersion = rowVersion;
                    state.CheckedClearVersion = clearVersion;
                }
                else state.CheckedRows = null;
            }
            if (_mapHexesUnloaded)
            {
                GameArea? area;
                uint residual;
                lock (state)
                {
                    area = state.Area;
                    residual = state.Mask;
                    state.Area = null;
                    state.Mask = 0;
                    state.CheckedRows = null;
                }
                if (residual != 0 && area is not null)
                    ClearMapHexMask(player, area, residual);
            }
        }
        else ClearMapHexState(player);
    }
}

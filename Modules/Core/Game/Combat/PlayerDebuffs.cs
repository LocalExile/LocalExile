using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.World;
using static Program;

/// <summary>
/// Debuffs that monsters' skills and grounds put on the player, for any of them: a curse, Withered, a trap's immobilise,
/// a tether's slow, standing in burning, caustic or desecrated ground. Each is a BuffDefinitions row with the stats it
/// gives the player (by name), drawn with S→C 0x1c1 (BuffRows.Add) and ended with 0x1c2.
/// <para>Its stats join the player's stat sources (GameEvents.PlayerStatSources: resistances, damage taken, movement),
/// and its <c>base_{type}_damage_taken_per_minute</c> (every ground_* row's: ground_fire_burn, caustic_cloud,
/// ground_desecration) is degeneration, less the player's resistance to the type, which the recovery deals
/// (Player.Degens).</para>
/// <para>A row that stacks (BuffRows.Row.Stacks: withered, tethered_debuff) adds an instance up to its limit, the one
/// that ends first giving way past it; any other row has one instance, which a new application replaces. A held debuff
/// (a ground's, while the player stands in it) has no time and ends when its holder lets go; one whose
/// holder also gives it
/// a time (a spider's web) runs out like a timed one, following the recipient's expiry rate. None outlives
/// the area.</para>
/// </summary>
public static partial class Game
{
    const ushort TemporalChainsPlayerBuffRow = 69;
    const ushort VulnerabilityPlayerBuffRow = 79;
    const ushort SilencePlayerBuffRow = 275;
    const ushort PacifyPlayerBuffRow = 2339;
    static readonly IReadOnlyDictionary<uint, int> SilencePlayerDebuffStats = new Dictionary<uint, int>
    {
        [Stat.SilenceCannotUseSpellsOrWarcries] = 1,
        [Stat.YouAreCursedWithSilence] = 1,
    };
    static readonly HashSet<uint> ExtraCurseRecipientStats =
    [
        Stat.ActionSpeedMinusPct,
        Stat.DoedreAuraDamagePlusPctFinal,
        Stat.BasePhysicalDamageOverTimeTakenPlusPct,
        Stat.CriticalStrikeChancePlusPct,
        Stat.BaseCriticalStrikeMultiplierPlus,
        Stat.BaseSelfCriticalStrikeMultiplierMinusPct,
        Stat.BaseDamageTakenPlusPct,
        Stat.DegenEffectPlusPct,
        Stat.SelfElementalStatusDurationMinusPct,
        Stat.SilenceCannotUseSpellsOrWarcries,
        Stat.CannotCastSpells,
        Stat.CannotUseWarcries,
    ];

    /// <summary>One debuff on the player: its 0x1c1 instance, row, the object it came from, its stats, when it ends
    /// (connection clock seconds; infinity while held without a time) and its holder (null if none).</summary>
    public sealed record PlayerDebuff(ushort Instance, ushort Row, uint Caster, IReadOnlyDictionary<uint, int> Stats,
        double Until, object? Holder)
    {
        public bool EndsOnDeath { get; init; }
        internal double ExpiryRate { get; init; } = 1;
        internal int Count { get; init; } = 1;
        internal MonsterSiphon? Siphon { get; init; }
        internal ushort RayStages { get; init; }
        internal IReadOnlyDictionary<uint, int>? RawCurseStats { get; set; }
        internal IReadOnlyDictionary<uint, int>? RawHinderStats { get; init; }
        internal int CurseCasterIncreased { get; init; }
        internal double CurseCasterMore { get; init; } = 1;
        internal int AppliedSelfEffect { get; set; }
        internal int AppliedSelfFinalEffect { get; set; }
    }

    sealed class PlayerDebuffSet
    {
        public readonly Lock BuffCommitGate = new();
        public readonly List<PlayerDebuff> Active = [];
        public volatile GameArea? GameArea;
        public uint? BlightShownSource;
        public readonly Dictionary<ushort, PlayerDebuff> ActiveCurses = [];
        public readonly Dictionary<ushort, PlayerDebuff> ActiveExposures = [];
        public readonly Dictionary<ushort, PlayerDebuff> ActiveGrounds = [];
        public double HinderImmuneUntil = double.NegativeInfinity, MaimImmuneUntil = double.NegativeInfinity;
        public double SiphonUntil = double.NegativeInfinity;
        public long Revision;
        public bool DegenerationDirty;
    }

    static readonly Store<Player, PlayerDebuffSet> DebuffsOf = new();

    // GroundEffectTypes.Fire, Ice and Lightning inflict their effects through held debuffs.
    public const ushort BurningGroundBuff = 166, ChilledGroundBuff = 168, ShockedGroundBuff = 232;
    static readonly ushort[] HostileGroundRows = [BurningGroundBuff, ChilledGroundBuff, ShockedGroundBuff];

    static bool IsHostileGroundRow(ushort row) =>
        row is BurningGroundBuff or ChilledGroundBuff or ShockedGroundBuff;

    static int FindActiveDebuff(PlayerDebuffSet set, PlayerDebuff debuff, int hint)
    {
        if ((uint)hint < (uint)set.Active.Count && ReferenceEquals(set.Active[hint], debuff)) return hint;
        for (int i = 0; i < set.Active.Count; i++)
            if (ReferenceEquals(set.Active[i], debuff)) return i;
        return -1;
    }

    static bool HasAilmentGround(Player player, double now, PlayerElementalAilments.Kind? exclude = null)
    {
        if (DebuffsOf.TryGetValue(player, out var set))
            lock (set)
            {
                if (ReferenceEquals(set.GameArea, player.Area))
                    foreach (var debuff in set.Active)
                        if (debuff.Until > now
                            && (exclude != PlayerElementalAilments.Kind.Chill
                                    && debuff.Row == ChilledGroundBuff
                                    && debuff.Stats.GetValueOrDefault(Stat.ActionSpeedMinusPctFromChill) > 0
                                || exclude != PlayerElementalAilments.Kind.Shock
                                    && debuff.Row == ShockedGroundBuff
                                    && debuff.Stats.GetValueOrDefault(Stat.BaseDamageTakenPlusPctFromShock) > 0))
                            return true;
            }
        return false;
    }

    /// <summary>A debuff for its time (seconds): a curse, Withered, an immobilise.</summary>
    public static Task AddPlayerDebuff(Player player, ushort row, uint caster, IReadOnlyDictionary<uint, int> stats,
        double seconds) => ApplyPlayerDebuff(player, row, caster, stats, seconds, null);

    internal static Task AddPlayerDebuff(Player player, ushort row, uint caster, IReadOnlyDictionary<uint, int> stats,
        double seconds, bool endsOnDeath, int casterIncreased = 0, double casterMore = 1) =>
        ApplyPlayerDebuff(player, row, caster, stats, seconds, null, endsOnDeath, casterIncreased, casterMore);

    internal static Task AddPlayerDebuffStacks(Player player, ushort row, uint caster, IReadOnlyDictionary<uint, int> stats,
        double seconds, int count, bool endsOnDeath = false) =>
        count <= 0 ? Task.CompletedTask
            : ApplyPlayerDebuff(player, row, caster, stats, seconds, null, endsOnDeath, stackCount: count);

    /// <summary>Same as the six-parameter form, with no count limit of its own.</summary>
    internal static Task AddCountedPlayerDebuff(Player player, ushort row, uint caster,
        IReadOnlyDictionary<uint, int> each, double seconds) =>
        AddCountedPlayerDebuff(player, row, caster, each, seconds, null);

    /// <summary>A timed debuff shown as one buff with a count: each application adds one to the count, up to the row's
    /// limit (<paramref name="maxCount"/> for a row the table gives none), and starts the time again.
    /// <paramref name="each"/> is what one of them gives.</summary>
    internal static Task AddCountedPlayerDebuff(Player player, ushort row, uint caster, IReadOnlyDictionary<uint, int> each,
        double seconds, int? maxCount)
    {
        int count = 1;
        if (DebuffsOf.TryGetValue(player, out var set))
        {
            double now = AreaTime(player);
            lock (set)
            {
                if (ReferenceEquals(set.GameArea, player.Area))
                    foreach (var debuff in set.Active)
                        if (debuff.Row == row && debuff.Holder is null && debuff.Until > now)
                            count = Math.Max(count, debuff.Count + 1);
            }
        }
        count = Math.Min(count, Math.Max(1, maxCount ?? BuffRows.Of(row)?.Limit ?? 1));
        return ApplyPlayerDebuff(player, row, caster,
            each.ToDictionary(pair => pair.Key, pair => ActorScale.Saturate((long)pair.Value * count)), seconds, null,
            displayStacks: (ushort)count);
    }

    /// <summary>A debuff kept until <see cref="ReleasePlayerDebuff"/> with the same holder (a ground's, while the player
    /// stands in it). Holding the same row with the same stats again changes nothing.</summary>
    public static Task HoldPlayerDebuff(Player player, object holder, ushort row, uint caster, IReadOnlyDictionary<uint, int> stats) =>
        ApplyPlayerDebuff(player, row, caster, stats, double.PositiveInfinity, holder);

    internal static Task HoldStackedPlayerDebuff(Player player, object holder, ushort row, uint caster,
        IReadOnlyDictionary<uint, int> stats, ushort stacks) =>
        ApplyPlayerDebuff(player, row, caster, stats, double.PositiveInfinity, holder, endsOnDeath: true, displayStacks: stacks);

    /// <summary>Ends the debuffs <paramref name="holder"/> keeps.</summary>
    public static async Task ReleasePlayerDebuff(Player player, object holder)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return;
        bool removed = false;
        lock (set.BuffCommitGate)
        {
            GameArea? area;
            List<PlayerDebuff> gone;
            lock (set)
            {
                area = set.GameArea;
                gone = [.. set.Active.Where(d => ReferenceEquals(d.Holder, holder))];
                if (gone.Count == 0) return;
                set.Active.RemoveAll(d => ReferenceEquals(d.Holder, holder));
                set.Revision++;
            }
            if (!player.Closed && area is not null)
                for (int i = 0; i < gone.Count; i++)
                    ClearPlayerDebuff(area, player, gone[i]);
            removed = true;
        }
        if (removed) await RefreshDebuffedPlayer(player);
    }

    /// <summary>Release a content module's held debuff in the owning frame, without retaining its code.</summary>
    public static void RetireHeldDebuff(Player player, object holder)
    {
        void Remove(GameArea area)
        {
            if (!DebuffsOf.TryGetValue(player, out var set)) return;
            List<PlayerDebuff>? removed = null;
            GameArea? capturedArea;
            lock (set.BuffCommitGate)
            {
                lock (set)
                {
                    capturedArea = set.GameArea;
                    for (int i = set.Active.Count - 1; i >= 0; i--)
                    {
                        var debuff = set.Active[i];
                        if (!ReferenceEquals(debuff.Holder, holder)) continue;
                        set.Active.RemoveAt(i);
                        (removed ??= []).Add(debuff);
                    }
                    if (removed is not null) set.Revision++;
                }
                if (removed is not null && !player.Closed && capturedArea is not null
                    && ReferenceEquals(capturedArea, area))
                {
                    foreach (var debuff in removed) ClearPlayerDebuff(capturedArea, player, debuff);
                }
            }
            if (removed is not null)
            {
                if (!player.Closed && ReferenceEquals(area, player.Area))
                    MarkPlayerStats(player, PlayerStatStep.Sources);
                double now = AreaTime(player);
                if (!player.Closed && ReferenceEquals(area, player.Area))
                {
                    ReconcileActiveHostileGrounds(player, set, now);
                    SyncGroundAilmentPcts(player, set, now);
                }
            }
        }
        var area = player.Area;
        if (area.Driven && !area.Owned) area.Defer(Remove);
        else Remove(area);
    }

    /// <summary>Clears held buffs from <see cref="GameArea.Buffs"/> synchronously during module unload before
    /// <see cref="DebuffsOf"/> is emptied, without mutating frame-owned debuff lists off-frame.</summary>
    internal static void ClearHeldPlayerDebuffOnUnload(Player player, object holder)
    {
        if (player.Closed || !DebuffsOf.TryGetValue(player, out var set)) return;
        lock (set.BuffCommitGate)
        {
            GameArea? area = null;
            List<PlayerDebuff>? toClear = null;
            lock (set)
            {
                area = set.GameArea;
                if (!ReferenceEquals(area, player.Area)) return;
                var active = set.Active;
                for (int i = 0; i < active.Count; i++)
                {
                    var debuff = active[i];
                    if (ReferenceEquals(debuff.Holder, holder))
                        (toClear ??= []).Add(debuff);
                }
            }
            if (toClear is null || area is null) return;
            for (int i = 0; i < toClear.Count; i++)
                ClearPlayerDebuff(area, player, toClear[i]);
        }
    }

    /// <summary>Clears all remaining hostile ground buffs and silent ground chill/shock synchronously during Game
    /// module unload, immediately before <see cref="RuleTables.Empty"/>, without mutating frame-owned debuff
    /// collections off-frame.</summary>
    internal static void ClearAllHostileGroundsOnUnload()
    {
        foreach (var (player, set) in DebuffsOf)
        {
            bool hadGroundAilment = false;
            lock (set.BuffCommitGate)
            {
                GameArea? area = null;
                List<PlayerDebuff>? toClear = null;
                if (!player.Closed)
                {
                    lock (set)
                    {
                        var currentArea = set.GameArea;
                        if (ReferenceEquals(currentArea, player.Area))
                        {
                            area = currentArea;
                            var active = set.Active;
                            for (int i = 0; i < active.Count; i++)
                            {
                                var debuff = active[i];
                                if (!IsHostileGroundRow(debuff.Row)) continue;
                                (toClear ??= []).Add(debuff);
                                if (debuff.Row is ChilledGroundBuff or ShockedGroundBuff) hadGroundAilment = true;
                            }
                            for (int r = 0; r < HostileGroundRows.Length; r++)
                            {
                                ushort row = HostileGroundRows[r];
                                if (!set.ActiveGrounds.TryGetValue(row, out var ground)) continue;
                                (toClear ??= []).Add(ground);
                                if (row is ChilledGroundBuff or ShockedGroundBuff) hadGroundAilment = true;
                            }
                        }
                    }
                }
                if (toClear is not null && area is not null)
                    for (int i = 0; i < toClear.Count; i++)
                    {
                        var debuff = toClear[i];
                        area.Buffs.Clear(player.Id, debuff.Row, debuff.Caster, tag: debuff.Instance);
                    }
            }
            if (hadGroundAilment
                || player.ElementalAilments.GroundChillPct != 0
                || player.ElementalAilments.GroundShockPct != 0)
                player.ElementalAilments.ClearGroundAilmentsSilent();
        }
    }

    /// <summary>Ends a timed debuff when its gameplay condition breaks it before its normal expiry.</summary>
    public static Task RemoveTimedPlayerDebuff(Player player, ushort row)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return Task.CompletedTask;
        bool removedAny = false;
        lock (set.BuffCommitGate)
        {
            GameArea? area;
            PlayerDebuff? removed = null;
            lock (set)
            {
                area = set.GameArea;
                if (!ReferenceEquals(area, player.Area)) return Task.CompletedTask;
                for (int i = 0; i < set.Active.Count; i++)
                {
                    var debuff = set.Active[i];
                    if (debuff.Row != row || debuff.Holder is not null) continue;
                    set.Active.RemoveAt(i);
                    removed = debuff;
                    set.Revision++;
                    break;
                }
            }
            if (removed is not null)
            {
                if (!player.Closed && area is not null) ClearPlayerDebuff(area, player, removed);
                removedAny = true;
            }
        }
        return removedAny ? RefreshDebuffedPlayer(player) : Task.CompletedTask;
    }

    /// <summary>Whether a debuff of this row is on the player now.</summary>
    public static bool HasPlayerDebuff(Player player, ushort row)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return false;
        double now = AreaTime(player);
        lock (set)
        {
            if (!ReferenceEquals(set.GameArea, player.Area)) return false;
            foreach (var debuff in set.Active)
                if (debuff.Row == row && debuff.Until > now) return true;
        }
        return false;
    }

    static int ThrusterBonus(Player player, double now)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return 0;
        lock (set)
        {
            if (!ReferenceEquals(set.GameArea, player.Area)) return 0;
            foreach (var debuff in set.Active)
                if (debuff.Row == BossKits.ThrusterDebuff && debuff.Until > now)
                    return debuff.Stats.GetValueOrDefault(Stat.SkillGrantedOmnitectThrusterDamagePlusPctFinal);
        }
        return 0;
    }

    static (int Count, double NextExpiry) PlayerWitherAt(Player player, double now)
    {
        int count = 0;
        double next = double.PositiveInfinity;
        if (DebuffsOf.TryGetValue(player, out var set))
            lock (set)
            {
                if (ReferenceEquals(set.GameArea, player.Area))
                    foreach (var debuff in set.Active)
                        if (debuff.Row == WitheredBuffRow && debuff.Until > now)
                        {
                            count++;
                            next = Math.Min(next, debuff.Until);
                        }
            }
        return (count, next);
    }

    static bool ContainsActiveRef(PlayerDebuffSet set, PlayerDebuff target)
    {
        for (int i = 0; i < set.Active.Count; i++)
            if (ReferenceEquals(set.Active[i], target)) return true;
        return false;
    }

    static PlayerDebuff? FindHeldDebuff(PlayerDebuffSet set, object holder, ushort row)
    {
        for (int i = 0; i < set.Active.Count; i++)
        {
            var d = set.Active[i];
            if (ReferenceEquals(d.Holder, holder) && d.Row == row) return d;
        }
        return null;
    }

    static bool IsBlockedByNonDamagingAilmentCap(Player player, ushort row, double now) =>
        PlayerStat(player, Stat.CannotHaveMoreThan1NonDamagingAilment) != 0
        && MasteryMechanics.HasActiveNonDamagingAilment(player, now,
            row == ChilledGroundBuff
                ? PlayerElementalAilments.Kind.Chill
                : PlayerElementalAilments.Kind.Shock);

    /// <summary>All active debuffs currently on the player (curses deduplicated to the strongest active
    /// per row).</summary>
    public static IReadOnlyList<PlayerDebuff> ActivePlayerDebuffs(Player player, double now)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return [];
        lock (set)
        {
            if (!ReferenceEquals(set.GameArea, player.Area) || set.Active.Count == 0)
                return [];
            var list = new List<PlayerDebuff>(set.Active.Count);
            Dictionary<ushort, int>? curseSlot = null;
            Dictionary<ushort, int>? exposureSlot = null;
            Dictionary<ushort, int>? groundSlot = null;
            foreach (var d in set.Active)
            {
                if (d.Until <= now) continue;
                if (IsPlayerCurseRow(d.Row))
                {
                    if ((curseSlot ??= []).TryGetValue(d.Row, out int prevIdx))
                    {
                        if (IsStrongerPlayerCurse(d.Row, d, list[prevIdx]))
                            list[prevIdx] = d;
                        continue;
                    }
                    curseSlot[d.Row] = list.Count;
                }
                else if (IsPlayerExposureRow(d.Row))
                {
                    if ((exposureSlot ??= []).TryGetValue(d.Row, out int prevIdx))
                    {
                        if (IsStrongerPlayerExposure(d, list[prevIdx]))
                            list[prevIdx] = d;
                        continue;
                    }
                    exposureSlot[d.Row] = list.Count;
                }
                else if (IsHostileGroundRow(d.Row))
                {
                    if ((groundSlot ??= []).TryGetValue(d.Row, out int prevIdx))
                    {
                        if (IsStrongerHostileGround(d.Row, d, list[prevIdx]))
                            list[prevIdx] = d;
                        continue;
                    }
                    groundSlot[d.Row] = list.Count;
                }
                list.Add(d);
            }
            return list;
        }
    }

    static readonly IReadOnlyDictionary<ushort, KeyValuePair<string, CurseCatalog.Definition>> PlayerCurseRows =
        CurseCatalog.All.GroupBy(curse => curse.Value.Buff).ToDictionary(group => group.Key, group => group.First());

    static bool IsPlayerCurseRow(ushort row) => PlayerCurseRows.ContainsKey(row) || row == SilencePlayerBuffRow;

    static bool IsPlayerExposureRow(ushort row) => Array.IndexOf(ExposureBuffRows, row) >= 0;

    /// <summary>Removes every curse on the player (Elemental Warding; the flask mod "of Warding",
    /// <c>local_flask_remove_curses_on_use</c>).</summary>
    public static void RemovePlayerCurses(Player player)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return;
        double now = AreaTime(player);
        if (!RemoveTimedPlayerCurses(player, set, now, out bool lostTemporalChains)) return;
        if (lostTemporalChains) LostTemporalChains(player, now);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    static bool RemoveTimedPlayerCurses(Player player, PlayerDebuffSet set, double now, out bool lostTemporalChains)
    {
        lostTemporalChains = false;
        List<(PlayerDebuff? Previous, PlayerDebuff? Winner)>? updates = null;
        GameArea? area;
        lock (set.BuffCommitGate)
        {
            HashSet<ushort>? touchedRows = null;
            lock (set)
            {
                area = set.GameArea;
                if (area is null || !ReferenceEquals(area, player.Area)) return false;
                for (int i = set.Active.Count - 1; i >= 0; i--)
                {
                    var debuff = set.Active[i];
                    if (debuff.Holder is not null || !IsPlayerCurseRow(debuff.Row)) continue;
                    set.Active.RemoveAt(i);
                    (touchedRows ??= []).Add(debuff.Row);
                }
                if (touchedRows is null) return false;
                foreach (ushort row in touchedRows)
                {
                    var winner = StrongestPlayerCurse(set, row, now);
                    set.ActiveCurses.TryGetValue(row, out var previous);
                    if (ReferenceEquals(winner, previous)) continue;
                    if (winner is null) set.ActiveCurses.Remove(row);
                    else set.ActiveCurses[row] = winner;
                    (updates ??= []).Add((previous, winner));
                    if (winner is null && row == TemporalChainsPlayerBuffRow && previous is not null)
                        lostTemporalChains = true;
                }
                set.Revision++;
            }
            if (updates is not null)
                for (int i = 0; i < updates.Count; i++)
                {
                    var (previous, winner) = updates[i];
                    if (previous is not null && previous.Row != 0)
                        area.Buffs.Clear(player.Id, previous.Row, previous.Caster, tag: previous.Instance);
                    if (winner is not null && winner.Row != 0)
                        area.Buffs.Set(player.Id, BuffRows.Spec(winner.Row, winner.Caster, winner.Stats,
                            double.IsFinite(winner.Until) ? winner.Until - now : null, winner.Instance));
                }
        }
        return true;
    }

    static bool IsCurseFlagStat(uint key) =>
        Stats.Name(key) is { } name
        && (name.StartsWith("you_are_cursed_", StringComparison.Ordinal) || name.StartsWith("cursed_by_", StringComparison.Ordinal));

    static bool IsAllowedPlayerCurseStat(ushort row, uint key)
    {
        if (key == Stat.BaseDealNoDamage) return row == PacifyPlayerBuffRow;
        if (CurseRecipientStats.Contains(key) || ExtraCurseRecipientStats.Contains(key) || IsCurseFlagStat(key))
            return true;
        if (BuffRows.Of(row) is { GrantedStats: { Count: > 0 } granted })
            for (int i = 0; i < granted.Count; i++)
                if (granted[i] == key) return true;
        return false;
    }

    // Raw curse skill stat sets include caster-side implicit stats such as base_deal_no_damage (because the curse
    // cast itself deals no hit damage), skill duration, and base radius. Strip non-recipient stats so being cursed
    // (for example by Temporal Chains) never zeroes the player's own outgoing damage or mutates their skill stats.
    static IReadOnlyDictionary<uint, int> SanitizePlayerCurseStats(ushort row, IReadOnlyDictionary<uint, int> stats)
    {
        if (stats.Count == 0) return stats;
        bool clean = true;
        foreach (var pair in stats)
            if (!IsAllowedPlayerCurseStat(row, pair.Key)) { clean = false; break; }
        if (clean) return stats;
        var filtered = new Dictionary<uint, int>(stats.Count);
        foreach (var (key, value) in stats)
            if (IsAllowedPlayerCurseStat(row, key)) filtered[key] = value;
        return filtered;
    }

    static bool PlayerUnaffectedByCurse(Player player, Func<uint, int> get, ushort row)
    {
        if (get(Stat.UnaffectedByCurses) != 0 || get(Stat.VirtualUnaffectedByCurses) != 0
            || get(Stat.Hexproof) != 0 || get(Stat.VirtualHexproof) != 0)
            return true;
        if (get(Stat.UnaffectedByCursesWhileAffectedByZealotry) != 0
            && AffectingAuras(player).Any(a => AuraCatalog.Family(a.EffectId) == "Zealotry"))
            return true;
        if (row == TemporalChainsPlayerBuffRow && (get(Stat.UnaffectedByTemporalChains) != 0
            || get(Stat.VirtualUnaffectedByTemporalChains) != 0
            || get(Stat.UnaffectedByTemporalChainsWhileAffectedByHaste) != 0
                && AffectingAuras(player).Any(a => AuraCatalog.Family(a.EffectId) == "Haste")))
            return true;
        if (row == VulnerabilityPlayerBuffRow && (get(Stat.VirtualUnaffectedByVulnerability) != 0
            || get(Stat.UnaffectedByVulnerabilityWhileAffectedByDetermination) != 0
                && AffectingAuras(player).Any(a => AuraCatalog.Family(a.EffectId) == "Determination")))
            return true;
        if (PlayerCurseRows.TryGetValue(row, out var curse) && curse.Key switch
        {
            "ElementalWeakness" => get(Stat.VirtualUnaffectedByElementalWeakness) != 0,
            "Flammability" => get(Stat.VirtualUnaffectedByFlammability) != 0,
            "Frostbite" => get(Stat.VirtualUnaffectedByFrostbite) != 0,
            "Conductivity" => get(Stat.VirtualUnaffectedByConductivity) != 0,
            "Enfeeble" => get(Stat.VirtualUnaffectedByEnfeeble) != 0
                || get(Stat.UnaffectedByEnfeebleWhileAffectedByGrace) != 0
                    && AffectingAuras(player).Any(a => AuraCatalog.Family(a.EffectId) == "Grace"),
            _ => false,
        })
            return true;
        return false;
    }

    static bool PlayerRejectsCurse(Player player, double now, IReadOnlyDictionary<uint, int> stats) =>
        PlayerCurseImmunityAt(player, now, stats.GetValueOrDefault) || player.FlaskGrounds.CurseImmune
        || WitchbaneImmunityActive(player, now) || ElementalWardingImmunityActive(player, now)
        || HasChainsOfEmancipationCurseImmunity(player, now, stats);

    static void TormentSilenceOnHitLocked(Player player, SpawnedMonster target)
    {
        if (!target.Hostile || target.Dead || target.Life == 0 || target.ObjectId == 0) return;
        int chance = target.Effects.CurseWhenHitPctSilenceValue;
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        _ = AddPlayerDebuff(player, SilencePlayerBuffRow, target.ObjectId, SilencePlayerDebuffStats, 3);
    }

    static IReadOnlyDictionary<uint, int> ScalePlayerCurseStats(IReadOnlyDictionary<uint, int> raw,
        int selfEffect, int selfFinalEffect, int casterIncreased = 0, double casterMore = 1)
    {
        long totalIncreased = (long)casterIncreased + selfEffect;
        if (totalIncreased == 0 && selfFinalEffect == 0 && casterMore == 1) return raw;
        long incPct = Math.Max(0L, 100L + totalIncreased);
        long finalPct = Math.Max(0L, 100L + selfFinalEffect);
        bool simpleInt = selfFinalEffect == 0 && casterMore == 1 && incPct <= int.MaxValue;
        bool exactDecimal = casterMore == 1;
        double factor = exactDecimal ? 0 : casterMore * (incPct / 100d) * (finalPct / 100d);
        var scaled = new Dictionary<uint, int>(raw.Count);
        foreach (var (key, value) in raw)
        {
            if (IsCurseFlagStat(key))
            {
                scaled[key] = value;
                continue;
            }
            int next;
            if (incPct == 0 || finalPct == 0 || casterMore <= 0)
                next = 0;
            else if (simpleInt)
                next = ActorScale.Saturate((long)value * incPct / 100);
            else if (exactDecimal)
            {
                decimal product = Math.Truncate((decimal)value * incPct * finalPct / 10000m);
                next = ActorScale.Saturate(product >= long.MaxValue ? long.MaxValue
                    : product <= long.MinValue ? long.MinValue : (long)product);
            }
            else
            {
                double product = Math.Truncate(value * factor);
                next = ActorScale.Saturate(double.IsNaN(product) ? 0
                    : product >= int.MaxValue ? int.MaxValue
                    : product <= int.MinValue ? int.MinValue : (long)product);
            }
            scaled[key] = next;
        }
        return scaled;
    }

    static bool StepScaledPlayerCurses(Player player, PlayerDebuffSet set)
    {
        (PlayerDebuff Debuff, IReadOnlyDictionary<uint, int> Raw, int AppliedSelf, int AppliedFinal)[] snapshot;
        int count = 0;
        GameArea? area;
        lock (set)
        {
            area = set.GameArea;
            if (area is null || !ReferenceEquals(area, player.Area) || set.Active.Count == 0) return false;
            snapshot = new (PlayerDebuff, IReadOnlyDictionary<uint, int>, int, int)[set.Active.Count];
            for (int i = 0; i < set.Active.Count; i++)
            {
                var debuff = set.Active[i];
                if (debuff.RawCurseStats is { } raw)
                    snapshot[count++] = (debuff, raw, debuff.AppliedSelfEffect, debuff.AppliedSelfFinalEffect);
            }
        }
        if (count == 0) return false;
        IReadOnlyDictionary<uint, int>? stats = null;
        int selfEffect = 0, selfFinalEffect = 0, temporalSelfEffect = 0;
        bool changed = false;
        for (int i = 0; i < count; i++)
        {
            var (debuff, raw, appliedSelf, appliedFinal) = snapshot[i];
            if (stats is null)
            {
                stats = PlayerStatValues(player);
                selfEffect = stats.GetValueOrDefault(Stat.CurseEffectOnSelfPlusPct);
                selfFinalEffect = stats.GetValueOrDefault(Stat.CurseEffectOnSelfPlusPctFinal);
                temporalSelfEffect = stats.GetValueOrDefault(Stat.TemporalChainsEffecivenessPlusPct);
            }
            int effectiveSelf = selfEffect + (debuff.Row == TemporalChainsPlayerBuffRow ? temporalSelfEffect : 0);
            if (appliedSelf == effectiveSelf && appliedFinal == selfFinalEffect) continue;
            var rescaled = ScalePlayerCurseStats(raw, effectiveSelf, selfFinalEffect,
                debuff.CurseCasterIncreased, debuff.CurseCasterMore);
            if (SameStats(debuff.Stats, rescaled))
            {
                lock (set)
                {
                    if (player.Closed || player.LeavingArea
                        || !ReferenceEquals(set.GameArea, area) || !ReferenceEquals(area, player.Area))
                        return changed;
                    if (FindActiveDebuff(set, debuff, i) >= 0)
                    {
                        debuff.AppliedSelfEffect = effectiveSelf;
                        debuff.AppliedSelfFinalEffect = selfFinalEffect;
                        set.Revision++;
                    }
                }
                continue;
            }
            ushort instance = area.Buffs.NextInstance();
            var nextCurse = debuff with
            {
                Instance = instance,
                Stats = rescaled,
                AppliedSelfEffect = effectiveSelf,
                AppliedSelfFinalEffect = selfFinalEffect,
            };
            lock (set)
            {
                if (player.Closed || player.LeavingArea
                    || !ReferenceEquals(set.GameArea, area) || !ReferenceEquals(area, player.Area))
                    return changed;
                int idx = FindActiveDebuff(set, debuff, i);
                if (idx >= 0)
                {
                    set.Active[idx] = nextCurse;
                    set.Revision++;
                    changed = true;
                }
            }
        }
        return changed;
    }

    static async Task<bool> ApplyPlayerDebuff(Player player, ushort row, uint caster, IReadOnlyDictionary<uint, int> stats,
        double seconds, object? holder, bool endsOnDeath = false, int casterIncreased = 0, double casterMore = 1,
        bool canReflect = true, bool allowLinkRedirect = true, ushort? displayStacks = null, int stackCount = 1, int stackLimit = 0, MonsterSiphon? siphon = null, ushort rayStages = 0)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InGracePeriod(player) || seconds <= 0) return false;
        double now = AreaTime(player);
        if (row == 207 && DynamicScalingStats.UnaffectedByDesecratedGround(player)) return false;
        if (FlaskMovementImmune(player, row, now)
            || row == MaimedBuffRow && PlayerAvoidsMaim(PlayerStatValues(player).GetValueOrDefault, AreaRng(player))
            || row == HinderedBuffRow && PlayerStatValues(player) is var own
                && (own.GetValueOrDefault(Stat.YouCannotBeHindered) != 0 || own.GetValueOrDefault(Stat.ImmuneToHinder) != 0))
            return false;
        if (siphon is not null && row == EssenceDrainBuffRow)
        {
            if (MercenaryEssenceDrainDebuff(player, siphon.Caster) is not { } drain) return false;
            stats = drain.Stats;
            seconds = drain.Seconds;
        }
        bool curse = PlayerCurseRows.TryGetValue(row, out var definition);
        bool isCurse = curse || row == SilencePlayerBuffRow;
        if (isCurse) stats = SanitizePlayerCurseStats(row, stats);
        if (allowLinkRedirect && isCurse && holder is null && LinkedCurseRedirectTarget(player, now) is { } linkCaster)
        {
            await ApplyPlayerDebuff(linkCaster, row, caster, stats, seconds, holder: null, endsOnDeath,
                casterIncreased, casterMore, canReflect, allowLinkRedirect: false);
            return false;
        }
        bool exposure = Array.IndexOf(ExposureBuffRows, row) >= 0;
        if (row == WitheredBuffRow)
        {
            var recipient = PlayerStatValues(player);
            if (recipient.GetValueOrDefault(Stat.ImmuneToWither) != 0) return false;
            if (holder is null)
            {
                int duration = recipient.GetValueOrDefault(Stat.SelfWitherDurationPlusPct);
                if (duration <= -100) return false;
                seconds *= 1 + duration / 100d;
            }
            int effect = recipient.GetValueOrDefault(Stat.WitheredEffectOnSelfPlusPct);
            if (effect != 0 && stats.TryGetValue(Stat.ChaosDamageTakenPlusPct, out int taken))
                stats = new Dictionary<uint, int>(stats)
                {
                    [Stat.ChaosDamageTakenPlusPct] = ActorScale.Saturate((long)Math.Round(taken * Math.Max(0, 1 + effect / 100d))),
                };
        }
        var defence = isCurse || exposure ? PlayerStatValues(player) : null;
        if (canReflect && holder is null && caster != 0 && caster != player.Id && curse && !definition.Value.Mark && defence is not null
            && (defence.GetValueOrDefault(Stat.ReflectCurses) != 0
                || RandomRolls.Chance(defence.GetValueOrDefault(Stat.ReflectHexesChancePct), 100, AreaRng(player))))
        {
            var reflected = new Dictionary<uint, int>(stats);
            reflected.TryAdd(Stat.BaseSkillEffectDuration, Math.Max(1000, (int)Math.Round(seconds * 1000)));
            var reflectLayout = player.Layout;
            void Reflect(GameArea area)
            {
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Layout, reflectLayout)) return;
                if (area.Monsters.TryGetValue(caster, out var casterMonster)
                    && casterMonster is { Dead: false, Life: > 0, Hostile: true })
                    ApplyCurseDataLocked(player, casterMonster, 0, definition.Key, reflected, AreaTime(player), false,
                        CharacterPlayerStats(player), canReflect: false);
            }
            if (player.Frames.Running) InArea(player, Reflect);
            else Reflect(player.Area);
        }
        if (defence is not null && (exposure && defence.GetValueOrDefault(Stat.ImmuneToExposure) != 0
            || row == SilencePlayerBuffRow && defence.GetValueOrDefault(Stat.CannotBeCursedWithSilence) != 0
            || isCurse && (PlayerRejectsCurse(player, now, defence)
                || row == SilencePlayerBuffRow && PlayerUnaffectedByCurse(player, defence.GetValueOrDefault, row))))
            return false;
        if (exposure && defence?.GetValueOrDefault(Stat.ExposureEffectPlusPct) is int exposureEffect and not 0)
        {
            long scale = Math.Max(0L, 100L + exposureEffect);
            stats = stats.ToDictionary(pair => pair.Key,
                pair => ActorScale.Saturate((long)pair.Value * scale / 100));
        }
        if (isCurse && holder is null && defence is not null)
        {
            // Scale once on the final recipient, including redirected and reflected hexes.
            int duration = defence.GetValueOrDefault(Stat.SelfCurseDurationPlusPct);
            if (duration <= -100) return false;
            seconds *= 1 + duration / 100d;
        }
        // Curses on the player (both hexes and marks) take the player's own CurseEffectOnSelfPlusPct (+Final), additive
        // with any caster curse effect (e.g. Shackles of the Wretched reflection). Boolean curse flag stats stay intact so
        // reduced or zero curse effect still preserves the cursed state.
        IReadOnlyDictionary<uint, int>? rawCurseStats = null;
        int appliedSelfEffect = 0, appliedSelfFinalEffect = 0;
        if (curse && defence is not null)
        {
            rawCurseStats = stats;
            appliedSelfEffect = defence.GetValueOrDefault(Stat.CurseEffectOnSelfPlusPct)
                + (row == TemporalChainsPlayerBuffRow ? defence.GetValueOrDefault(Stat.TemporalChainsEffecivenessPlusPct) : 0);
            appliedSelfFinalEffect = defence.GetValueOrDefault(Stat.CurseEffectOnSelfPlusPctFinal);
            stats = ScalePlayerCurseStats(stats, appliedSelfEffect, appliedSelfFinalEffect, casterIncreased, casterMore);
        }
        double expiryRate = 1;
        if (double.IsFinite(seconds) && row != PacifyPlayerBuffRow)
        {
            expiryRate = RecipientEffectTime.Rate(isCurse ? 5 : 2, (defence ?? PlayerStatValues(player)).GetValueOrDefault,
                temporalChains: row == TemporalChainsPlayerBuffRow);
            seconds /= expiryRate;
        }
        var set = DebuffsOf.GetValue(player, _ => new());
        var info = BuffRows.Of(row);
        var area = player.Area;
        bool checkAilmentCap = row is ChilledGroundBuff or ShockedGroundBuff;
        bool? blockNonDamagingAilment = null;
        if (checkAilmentCap && holder is not null)
        {
            bool preUnchanged = false;
            lock (set)
            {
                if (ReferenceEquals(set.GameArea, area)
                    && FindHeldDebuff(set, holder, row) is { } held)
                {
                    var existing = held.RawHinderStats ?? held.Stats;
                    preUnchanged = ReferenceEquals(existing, stats) || SameStats(existing, stats);
                }
            }
            if (!preUnchanged)
                blockNonDamagingAilment = IsBlockedByNonDamagingAilmentCap(player, row, now);
        }
        else if (checkAilmentCap)
        {
            blockNonDamagingAilment = IsBlockedByNonDamagingAilmentCap(player, row, now);
        }
        int maxToAdd = row != 0 && rayStages == 0 && (stackLimit > 0 || info is { Stacks: true })
            ? holder is null
                ? Math.Max(1, (stackLimit > 0 ? stackLimit : info!.Limit) is var lim and > 0
                    ? Math.Min(stackCount, lim) : stackCount)
                : 1
            : 1;
        List<PlayerDebuff> replaced = [];
        List<PlayerDebuff>? addedDebuffs = null;
        ushort? stacks = null;
        ushort? reusedRayInstance = null;
        bool unchangedHeld = false;
        bool dominatedExposure = false;
        bool blockedByAilmentCap = false;
        bool areaChanged = false;
        int toAdd = 1;
        double until = now + seconds; // infinite for a held one, unless its source gives it a time too (a spider's web)
        bool cancelOnDeath = endsOnDeath || info?.CancelOnDeath == true;
        bool sendBuff = row is not (0 or BlightBuffRow) && !isCurse && !exposure && !IsHostileGroundRow(row);
        ushort firstInstance = 0;
        ushort[]? extraInstances = null;
        bool instancesAllocated = false;
        while (true)
        {
            bool needAilmentCapCheck = false;
            replaced.Clear();
            addedDebuffs = null;
            stacks = null;
            reusedRayInstance = null;
            unchangedHeld = false;
            dominatedExposure = false;
            blockedByAilmentCap = false;
            areaChanged = false;
            toAdd = 1;
            lock (set.BuffCommitGate)
            {
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)) return false;
                // Allocate buff instance ids outside lock (set) so AreaBuffs.gate never nests inside lock (set).
                if (!instancesAllocated)
                {
                    if (maxToAdd == 1)
                        firstInstance = area.Buffs.NextInstance();
                    else
                    {
                        extraInstances = new ushort[maxToAdd];
                        for (int i = 0; i < maxToAdd; i++)
                            extraInstances[i] = area.Buffs.NextInstance();
                    }
                    instancesAllocated = true;
                }
                lock (set)
                {
                    if (!ReferenceEquals(player.Area, area))
                    {
                        areaChanged = true;
                    }
                    else
                    {
                        if (!ReferenceEquals(set.GameArea, area))
                        {
                            set.Active.Clear();
                            set.ActiveCurses.Clear();
                            set.ActiveExposures.Clear();
                            set.ActiveGrounds.Clear();
                            set.BlightShownSource = null;
                            set.HinderImmuneUntil = set.MaimImmuneUntil = double.NegativeInfinity;
                            set.SiphonUntil = double.NegativeInfinity;
                            set.GameArea = area;
                            set.Revision++;
                        }
                        if (holder is not null && FindHeldDebuff(set, holder, row) is { } held)
                        {
                            var existing = held.RawHinderStats ?? held.Stats;
                            if (ReferenceEquals(existing, stats) || SameStats(existing, stats))
                            {
                                if (rawCurseStats is not null)
                                {
                                    held.RawCurseStats = rawCurseStats;
                                    held.AppliedSelfEffect = appliedSelfEffect;
                                    held.AppliedSelfFinalEffect = appliedSelfFinalEffect;
                                }
                                unchangedHeld = true;
                            }
                            else
                            {
                                replaced.Add(held);
                                set.Active.Remove(held);
                            }
                        }
                        if (!unchangedHeld)
                        {
                            if (replaced.Count == 0 && checkAilmentCap)
                            {
                                if (blockNonDamagingAilment is null)
                                    needAilmentCapCheck = true;
                                else if (blockNonDamagingAilment.Value)
                                    blockedByAilmentCap = true;
                            }
                            if (!needAilmentCapCheck && !blockedByAilmentCap)
                            {
                                foreach (var expired in set.Active.Where(d => d.Until <= now).ToArray())
                                {
                                    replaced.Add(expired);
                                    set.Active.Remove(expired);
                                }
                                if (row != 0 && rayStages == 0 && (stackLimit > 0 || info is { Stacks: true }))
                                {
                                    int limit = stackLimit > 0 ? stackLimit : info!.Limit;
                                    toAdd = holder is null
                                        ? Math.Max(1, limit > 0 ? Math.Min(stackCount, limit) : stackCount) : 1;
                                    var same = set.Active.Where(d => d.Row == row && d.Holder is null).ToList();
                                    if (holder is null && limit > 0 && same.Count + toAdd > limit)
                                    {
                                        int evict = same.Count + toAdd - limit;
                                        foreach (var oldest in same.OrderBy(d => d.Until).Take(evict))
                                        {
                                            replaced.Add(oldest);
                                            set.Active.Remove(oldest);
                                        }
                                    }
                                }
                                else if (row != 0 && holder is null)
                                {
                                    if (exposure)
                                    {
                                        // Keep the strongest Exposure per element: never overwrite a stronger active
                                        // exposure with a weaker one. Retain non-dominated exposures (e.g. a weaker
                                        // exposure with longer remaining duration) so they can take over if the
                                        // stronger exposure expires first.
                                        double newUntil = now + seconds;
                                        long newStrength = ExposureStatsStrength(stats);
                                        for (int i = 0; i < set.Active.Count; i++)
                                        {
                                            var existing = set.Active[i];
                                            if (existing.Row != row || existing.Holder is not null
                                                || existing.Until <= now) continue;
                                            if (ExposureStrength(existing) >= newStrength
                                                && existing.Until >= newUntil)
                                            {
                                                dominatedExposure = true;
                                                break;
                                            }
                                        }
                                        if (!dominatedExposure)
                                            for (int i = set.Active.Count - 1; i >= 0; i--)
                                            {
                                                var existing = set.Active[i];
                                                if (existing.Row != row || existing.Holder is not null) continue;
                                                if (ExposureStrength(existing) <= newStrength
                                                    && existing.Until <= newUntil)
                                                {
                                                    replaced.Add(existing);
                                                    set.Active.RemoveAt(i);
                                                }
                                            }
                                    }
                                    else
                                    {
                                        // Omnitect's Thruster refreshes one visible count. Its bonus belongs to this
                                        // target and affects only subsequent thruster hits while the count is live.
                                        const uint key = Stat.SkillGrantedOmnitectThrusterDamagePlusPctFinal;
                                        if (row == BossKits.ThrusterDebuff && info is { MergeMode: 2, Limit: > 0 }
                                            && stats.GetValueOrDefault(key) is > 0 and int step)
                                        {
                                            int prevBonus = 0;
                                            for (int i = 0; i < set.Active.Count; i++)
                                            {
                                                var debuff = set.Active[i];
                                                if (debuff.Row == BossKits.ThrusterDebuff && debuff.Until > now)
                                                {
                                                    prevBonus = debuff.Stats.GetValueOrDefault(key);
                                                    break;
                                                }
                                            }
                                            int previous = prevBonus / step;
                                            stacks = (ushort)Math.Clamp(1L + previous, 1,
                                                Math.Min(ushort.MaxValue, info.Limit));
                                            stats = new Dictionary<uint, int>(stats)
                                            {
                                                [key] = ActorScale.Saturate((long)step * stacks.Value),
                                            };
                                        }
                                        foreach (var same in set.Active.Where(d => d.Row == row && d.Holder is null
                                            && ((!isCurse && rayStages == 0)
                                                || caster != 0 && d.Caster == caster)).ToArray())
                                        {
                                            set.Active.Remove(same);
                                            // Scorching Ray keeps one layer per caster: update that layer in place
                                            // instead of removing and re-adding a new instance (client icon flicker).
                                            if (rayStages > 0 && reusedRayInstance is null)
                                                reusedRayInstance = same.Instance;
                                            else replaced.Add(same);
                                        }
                                    }
                                }
                                if (!dominatedExposure)
                                {
                                    for (int i = 0; i < toAdd; i++)
                                    {
                                        ushort instance = reusedRayInstance
                                            ?? (extraInstances is not null ? extraInstances[i] : firstInstance);
                                        var added = new PlayerDebuff(instance, row, caster, stats, until, holder)
                                        {
                                            EndsOnDeath = cancelOnDeath,
                                            ExpiryRate = expiryRate,
                                            Count = displayStacks ?? stacks ?? 1,
                                            RawCurseStats = rawCurseStats,
                                            Siphon = siphon, RayStages = rayStages,
                                            RawHinderStats = row == HinderedBuffRow ? stats : null,
                                            CurseCasterIncreased = casterIncreased,
                                            CurseCasterMore = casterMore,
                                            AppliedSelfEffect = appliedSelfEffect,
                                            AppliedSelfFinalEffect = appliedSelfFinalEffect,
                                        };
                                        set.Active.Add(added);
                                        if (sendBuff)
                                            (addedDebuffs ??= []).Add(added);
                                    }
                                }
                                if (replaced.Count > 0 || !dominatedExposure)
                                    set.Revision++;
                            }
                            else if (replaced.Count > 0)
                                set.Revision++;
                        }
                    }
                }
                if (!needAilmentCapCheck && !areaChanged && !unchangedHeld && !blockedByAilmentCap)
                {
                    for (int i = 0; i < replaced.Count; i++)
                        ClearPlayerDebuff(area, player, replaced[i]);
                    // Each debuff is a buff of its own (its instance number is its tag: a row that stacks has several
                    // from one caster). Curses, exposures, and hostile ground buffs never stack across sources:
                    // RefreshDebuffedPlayer presents only the strongest active instance per row.
                    if (addedDebuffs is not null)
                        for (int i = 0; i < addedDebuffs.Count; i++)
                        {
                            var added = addedDebuffs[i];
                            var buff = BuffRows.Spec(row, caster, stats,
                                double.IsFinite(seconds) ? seconds : null, added.Instance);
                            if ((rayStages > 0 ? rayStages : displayStacks ?? stacks) is { } count)
                                buff = buff with { Stacks = (ushort)count };
                            if (reusedRayInstance is not null && rayStages > 0)
                                buff = buff with { KeepInstance = true };
                            area.Buffs.Set(player.Id, buff);
                        }
                }
            }
            if (!needAilmentCapCheck) break;
            blockNonDamagingAilment = IsBlockedByNonDamagingAilmentCap(player, row, now);
        }
        if (areaChanged) return false;
        if (unchangedHeld)
        {
            if (row is ChilledGroundBuff or ShockedGroundBuff)
                SyncGroundAilmentPcts(player, set, now);
            return false;
        }
        if (blockedByAilmentCap) return false;
        if (dominatedExposure)
        {
            if (replaced.Count > 0) await RefreshDebuffedPlayer(player);
            return false;
        }
        if (row != 0)
            Console.WriteLine($"[gateway] the player gets {(toAdd > 1 ? $"{toAdd}x " : "")}" +
                $"{info?.Id ?? row.ToString()} from 0x{caster:x}" +
                (double.IsFinite(seconds) ? $" for {seconds:0.#} s" : " while in it"));
        await RefreshDebuffedPlayer(player);
        return true;
    }

    sealed record ChannelCurseRemoval(int Generation, double At);
    static readonly Store<Player, ChannelCurseRemoval> ChannelCurseRemovals = new();

    static readonly Store<Player, ChannelCurseRemoval> ChannelArcaneSurges = new();

    static void ArmPaidChannelThresholds(Player player, int generation, double now)
    {
        ChannelCurseRemovals.Remove(player);
        ChannelArcaneSurges.Remove(player);
        if (CombatLifetime is not { IsActive: true }) return;
        var stats = PlayerStatValues(player);
        if (stats.GetValueOrDefault(Stat.RemoveXCursesAfterChannellingFor2Seconds) > 0)
            ChannelCurseRemovals.Add(player, new(generation, now + 2));
        if (stats.GetValueOrDefault(Stat.GainArcaneSurgeFor4SecondsAfterChannellingFor1Second) != 0)
            ChannelArcaneSurges.Add(player, new(generation, now + 1));
    }

    static void AdvanceArcaneSurgeOnChannel(Player player, double now)
    {
        if (!ChannelArcaneSurges.TryGetValue(player, out var pending) || now < pending.At) return;
        ChannelArcaneSurges.Remove(player);
        if (player.PaidChannel is { } payment && payment.Generation == pending.Generation && PaidChannelCurrent(player, payment)
            && PlayerStatValues(player).GetValueOrDefault(Stat.GainArcaneSurgeFor4SecondsAfterChannellingFor1Second) != 0)
            GainArcaneSurgeLocked(player, now);
    }

    static int DueChannelCurseRemoval(Player player, double now)
    {
        if (!ChannelCurseRemovals.TryGetValue(player, out var removal) || now < removal.At) return 0;
        ChannelCurseRemovals.Remove(player);
        return player.PaidChannel is { } payment && payment.Generation == removal.Generation && PaidChannelCurrent(player, payment)
            ? PlayerStatValues(player).GetValueOrDefault(Stat.RemoveXCursesAfterChannellingFor2Seconds) : 0;
    }

    static bool HasGluttonyAura(Player player)
    {
        foreach (var aura in player.Auras.Values)
            if (aura.AffectsSelf && aura.EffectId == GluttonyOfElementsEffect) return true;
        foreach (var aura in player.ReceivedAuras.Values)
            if (aura.EffectId == GluttonyOfElementsEffect) return true;
        return false;
    }

    // Only the remaining portion follows changes in the recipient's clock. Keep untimed held sources and
    // Pacify independent of that clock, and never let Temporal Chains slow its own countdown.
    static void RetimePlayerDebuffs(Player player, PlayerDebuffSet set, double now)
    {
        PlayerDebuff[] snapshot;
        lock (set)
        {
            if (set.Active.Count == 0) return;
            snapshot = [.. set.Active];
        }
        double? ordinary = null, chains = null;
        bool reconcile = false;
        for (int i = 0; i < snapshot.Length; i++)
        {
            var d = snapshot[i];
            if (!double.IsFinite(d.Until) || d.Until <= now || d.Row == PacifyPlayerBuffRow) continue;
            double rate = d.Row == TemporalChainsPlayerBuffRow
                ? chains ??= RecipientEffectTime.Rate(5, PlayerStatValues(player).GetValueOrDefault, temporalChains: true)
                : ordinary ??= RecipientEffectTime.Rate(2, PlayerStatValues(player).GetValueOrDefault);
            if (rate == d.ExpiryRate) continue;
            double until = RecipientEffectTime.RetimedDeadline(d.Until, now, d.ExpiryRate, rate);
            lock (set.BuffCommitGate)
            {
                GameArea? area = null;
                bool updated = false;
                lock (set)
                {
                    if (!ReferenceEquals(set.GameArea, player.Area)) return;
                    int idx = FindActiveDebuff(set, d, i);
                    if (idx >= 0)
                    {
                        set.Active[idx] = d with { Until = until, ExpiryRate = rate };
                        area = set.GameArea;
                        set.Revision++;
                        updated = true;
                    }
                }
                if (!updated) continue;
                if (IsPlayerCurseRow(d.Row) || IsPlayerExposureRow(d.Row)) reconcile = true;
                else if (d.Row != 0 && area is not null
                    && area.Buffs.Get(player.Id, d.Row, d.Caster, tag: d.Instance) is { } buff)
                    area.Buffs.Set(player.Id, buff with { U68 = Buff.Seconds(until - now) });
            }
        }
        if (!reconcile) return;
        ReconcileActivePlayerCurses(player, set, now);
        ReconcileActivePlayerExposures(player, set, now);
        SyncGroundAilmentPcts(player, set, now);
    }

    /// <summary>Each AI step: the debuffs whose time is up end; after an area change the old area's are dropped (the new
    /// instance has none of their looks to remove).</summary>
    internal static async Task PlayerDebuffsTick(Player player)
    {
        double now = AreaTime(player);
        AdvanceArcaneSurgeOnChannel(player, now);
        int removeCurses = DueChannelCurseRemoval(player, now);
        bool selfCurseAura = HasSelfCurseAura(player);
        if (!DebuffsOf.TryGetValue(player, out var set))
        {
            if (!selfCurseAura) return;
            set = DebuffsOf.GetValue(player, static _ => new());
        }
        bool empty;
        lock (set) empty = set.Active.Count == 0 && !set.DegenerationDirty;
        if (empty && !selfCurseAura) return;
        bool gluttonyImmune = HasGluttonyAura(player);
        List<PlayerDebuff>? gone = null;
        bool areaChanged;
        bool dead = player.PlayerLife == 0;
        GameArea? capturedArea;
        lock (set.BuffCommitGate)
        {
            lock (set)
            {
                capturedArea = set.GameArea;
                areaChanged = !ReferenceEquals(capturedArea, player.Area);
                for (int i = set.Active.Count - 1; i >= 0; i--)
                {
                    var d = set.Active[i];
                    if (!areaChanged && d.Until > now && (!dead || !d.EndsOnDeath)
                        && (!gluttonyImmune || !PlayerCurseRows.ContainsKey(d.Row))) continue;
                    if (!areaChanged) (gone ??= []).Add(d);
                    set.Active.RemoveAt(i);
                }
                if (areaChanged)
                {
                    set.ActiveCurses.Clear();
                    set.ActiveExposures.Clear();
                    set.ActiveGrounds.Clear();
                    set.BlightShownSource = null;
                    set.HinderImmuneUntil = set.MaimImmuneUntil = double.NegativeInfinity;
                    set.SiphonUntil = double.NegativeInfinity;
                    set.GameArea = player.Area;
                    set.Revision++;
                }
                else
                {
                    if (removeCurses > 0)
                    {
                        // Persistent sources keep their own conditions; this dispels applied, timed curses.
                        for (int i = 0; i < set.Active.Count && removeCurses > 0;)
                        {
                            var debuff = set.Active[i];
                            if (debuff.Holder is null && IsPlayerCurseRow(debuff.Row))
                            {
                                set.Active.RemoveAt(i);
                                (gone ??= []).Add(debuff);
                                removeCurses--;
                                continue;
                            }
                            i++;
                        }
                    }
                    if (gone is not null) set.Revision++;
                }
            }
            if (!areaChanged && gone is not null && !player.Closed && capturedArea is not null)
                for (int i = 0; i < gone.Count; i++)
                    ClearPlayerDebuff(capturedArea, player, gone[i]);
        }
        if (!areaChanged) RetimePlayerDebuffs(player, set, now);
        bool selfCursesChanged = StepSelfCurseAuras(player, set, now, selfCurseAura && !gluttonyImmune);
        bool scaledCursesChanged = StepScaledPlayerCurses(player, set);
        // The resistances the degeneration is less of can change with anything else the player has.
        RefreshDebuffDegenerationLocked(player, set);
        if (gone is null && !areaChanged && !selfCursesChanged && !scaledCursesChanged) return;
        await RefreshDebuffedPlayer(player);
    }

    static bool IsGluttonyOfElementsActive(Player player) => HasGluttonyAura(player);

    static bool FlaskMovementImmune(Player player, ushort row, double now)
    {
        if (row is not (MaimedBuffRow or HinderedBuffRow) || !DebuffsOf.TryGetValue(player, out var set))
            return false;
        lock (set)
            return ReferenceEquals(set.GameArea, player.Area)
                && now < (row == MaimedBuffRow ? set.MaimImmuneUntil : set.HinderImmuneUntil);
    }

    static void ClearFlaskMovementImmunity(Player player)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return;
        lock (set)
            set.HinderImmuneUntil = set.MaimImmuneUntil = double.NegativeInfinity;
    }

    static void ProtectFlaskMovementDebuffsLocked(Player player, IReadOnlyDictionary<uint, int> local, double now)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return;
        int maim = local.GetValueOrDefault(Stat.LocalFlaskImmuneToMaimForXSecondsIfMaimed);
        int hinder = local.GetValueOrDefault(Stat.LocalFlaskImmuneToHinderForXSecondsIfHindered);
        bool removeMaim = false, removeHinder = false;
        lock (set)
        {
            if (!ReferenceEquals(set.GameArea, player.Area)) return;
            if (maim > 0)
                for (int i = 0; i < set.Active.Count; i++)
                    if (set.Active[i].Row == MaimedBuffRow && set.Active[i].Until > now)
                    { removeMaim = true; break; }
            if (hinder > 0)
                for (int i = 0; i < set.Active.Count; i++)
                    if (set.Active[i].Row == HinderedBuffRow && set.Active[i].Until > now)
                    { removeHinder = true; break; }
            if (removeMaim) set.MaimImmuneUntil = Math.Max(set.MaimImmuneUntil, now + maim);
            if (removeHinder) set.HinderImmuneUntil = Math.Max(set.HinderImmuneUntil, now + hinder);
        }
        if (removeMaim || removeHinder) RemoveMovementDebuffsLocked(player, set, removeMaim, removeHinder);
    }

    static void RemoveFlaskMovementDebuffsLocked(Player player, int removesMovementDebuffs)
    {
        if (removesMovementDebuffs == 0 || !DebuffsOf.TryGetValue(player, out var set)) return;
        bool sameArea;
        lock (set) sameArea = ReferenceEquals(set.GameArea, player.Area);
        if (sameArea)
            RemoveMovementDebuffsLocked(player, set, removeMaim: true, removeHinder: true);
    }

    static void RemoveMovementDebuffsLocked(Player player, PlayerDebuffSet set, bool removeMaim, bool removeHinder)
    {
        List<PlayerDebuff>? removed = null;
        lock (set.BuffCommitGate)
        {
            GameArea? area;
            lock (set)
            {
                area = set.GameArea;
                for (int i = set.Active.Count - 1; i >= 0; i--)
                {
                    var debuff = set.Active[i];
                    if (!(removeMaim && debuff.Row == MaimedBuffRow)
                        && !(removeHinder && debuff.Row == HinderedBuffRow)) continue;
                    set.Active.RemoveAt(i);
                    (removed ??= []).Add(debuff);
                }
                if (removed is not null) set.Revision++;
            }
            if (removed is null) return;
            if (area is not null)
                foreach (var debuff in removed)
                    ClearPlayerDebuff(area, player, debuff);
        }
        foreach (var debuff in removed)
            if (debuff.Row == HinderedBuffRow && PlayerMonsterAuraExposures.TryGetValue(player, out var exposure)
                && ReferenceEquals(debuff.Holder, exposure.HinderHolder))
                exposure.HinderPct = 0;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        Automation(player).StatRevision++;
    }

    static void ClearPlayerDebuff(Player player, PlayerDebuff debuff) =>
        ClearPlayerDebuff(player.Area, player, debuff);

    static void ClearPlayerDebuff(GameArea area, Player player, PlayerDebuff debuff)
    {
        if (debuff.Row is not (0 or BlightBuffRow) && !IsPlayerCurseRow(debuff.Row)
            && !IsPlayerExposureRow(debuff.Row) && !IsHostileGroundRow(debuff.Row))
            area.Buffs.Clear(player.Id, debuff.Row, debuff.Caster, tag: debuff.Instance);
    }

    static bool HasActivePlayerCurses(Player player)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return false;
        double now = AreaTime(player);
        lock (set)
        {
            if (!ReferenceEquals(set.GameArea, player.Area)) return false;
            for (int i = 0; i < set.Active.Count; i++)
            {
                var d = set.Active[i];
                if (d.Until > now && IsPlayerCurseRow(d.Row)) return true;
            }
            return false;
        }
    }

    internal static bool HasRemovablePlayerCurse(Player player)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return false;
        lock (set)
            return ReferenceEquals(set.GameArea, player.Area)
                && set.Active.Any(debuff => debuff.Holder is null && IsPlayerCurseRow(debuff.Row));
    }

    internal static async Task CleanseTimeOfNeedCursesAsync(Player player)
    {
        if (DebuffsOf.TryGetValue(player, out var set))
        {
            bool any = false;
            lock (set.BuffCommitGate)
            {
                GameArea? area;
                PlayerDebuff[] curses = [];
                lock (set)
                {
                    area = set.GameArea;
                    if (ReferenceEquals(area, player.Area))
                    {
                        curses = [.. set.Active.Where(debuff => debuff.Holder is null && IsPlayerCurseRow(debuff.Row))];
                        foreach (var curse in curses) set.Active.Remove(curse);
                        if (curses.Length > 0) set.Revision++;
                    }
                }
                if (curses.Length > 0)
                {
                    if (!player.Closed && area is not null)
                        foreach (var curse in curses) ClearPlayerDebuff(area, player, curse);
                    any = true;
                }
            }
            if (any) await RefreshDebuffedPlayer(player);
        }
        await MapHarbinger.ClearHarbingerPlayerCursesAsync(player);
    }

    static async Task ClearDeathDebuffs(Player player)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return;
        bool any = false;
        lock (set.BuffCommitGate)
        {
            GameArea? area;
            PlayerDebuff[] ended;
            lock (set)
            {
                area = set.GameArea;
                if (!ReferenceEquals(area, player.Area)) return;
                ended = set.Active.Where(debuff => debuff.EndsOnDeath).ToArray();
                if (ended.Length == 0) return;
                set.Active.RemoveAll(debuff => debuff.EndsOnDeath);
                set.Revision++;
            }
            if (!player.Closed && area is not null)
                foreach (var debuff in ended) ClearPlayerDebuff(area, player, debuff);
            any = true;
        }
        if (any) await RefreshDebuffedPlayer(player);
    }

    /// <summary>The player's pools, movement and degeneration after the debuffs changed, and the stats the client shows.</summary>
    static async Task RefreshDebuffedPlayer(Player player)
    {
        if (player.Closed) return;
        var set = DebuffsOf.GetValue(player, _ => new());
        double now = AreaTime(player);
        PresentPlayerBlight(player, set, now);
        ReconcilePlayerHinders(player, set, now);
        ReconcileActivePlayerCurses(player, set, now);
        ReconcileActivePlayerExposures(player, set, now);
        ReconcileActiveHostileGrounds(player, set, now);
        SyncGroundAilmentPcts(player, set, now);
        player.Pools = PoolsFor(player, player.Pools.Level);
        var stats = PlayerStatValues(player);
        double buffExpiryRate = RecipientEffectTime.Rate(1, stats.GetValueOrDefault);
        RetimeVaalReapCapacity(player, now, buffExpiryRate);
        RetimeTriggeredGuard(player, now, buffExpiryRate);
        player.IncomingAilments.SetExpiryRate(now, stats.GetValueOrDefault);
        RefreshDebuffDegenerationLocked(player, set);
        if (stats.GetValueOrDefault(Stat.LifeRecoveryRatePlusPctPerWitherOnSelf) != 0)
            MarkPlayerStats(player, PlayerStatStep.Recovery);
        if (!PublishByFrame(player, PlayerStatChange.Sources))
        {
            player.ApplyMovementSpeedAt(now);
            await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), null);
        }
    }

    static void ReconcileActiveHostileGrounds(Player player, PlayerDebuffSet set, double now)
    {
        for (int r = 0; r < HostileGroundRows.Length; r++)
        {
            ushort row = HostileGroundRows[r];
            lock (set.BuffCommitGate)
            {
                GameArea? area;
                PlayerDebuff? winner, previous;
                lock (set)
                {
                    area = set.GameArea;
                    if (area is null || !ReferenceEquals(area, player.Area)) return;
                    winner = StrongestHostileGround(set, row, now);
                    set.ActiveGrounds.TryGetValue(row, out previous);
                    if (ReferenceEquals(winner, previous)) continue;
                    if (winner is null) set.ActiveGrounds.Remove(row);
                    else set.ActiveGrounds[row] = winner;
                    set.Revision++;
                }
                if (previous is not null)
                    area.Buffs.Clear(player.Id, previous.Row, previous.Caster, tag: previous.Instance);
                if (winner is not null)
                    area.Buffs.Set(player.Id, BuffRows.Spec(winner.Row, winner.Caster, winner.Stats,
                        double.IsFinite(winner.Until) ? winner.Until - now : null, winner.Instance));
            }
        }
    }

    static int HostileGroundStrength(ushort row, PlayerDebuff d) => row switch
    {
        BurningGroundBuff => d.Stats.GetValueOrDefault(Stat.BaseFireDamageTakenPerMinute),
        ChilledGroundBuff => d.Stats.GetValueOrDefault(Stat.ActionSpeedMinusPctFromChill),
        ShockedGroundBuff => d.Stats.GetValueOrDefault(Stat.BaseDamageTakenPlusPctFromShock),
        _ => 0,
    };

    static bool IsStrongerHostileGround(ushort row, PlayerDebuff candidate, PlayerDebuff current)
    {
        int candidateStrength = HostileGroundStrength(row, candidate);
        int currentStrength = HostileGroundStrength(row, current);
        return candidateStrength != currentStrength
            ? candidateStrength > currentStrength
            : candidate.Until > current.Until;
    }

    static PlayerDebuff? StrongestHostileGround(PlayerDebuffSet set, ushort row, double now)
    {
        PlayerDebuff? best = null;
        for (int i = 0; i < set.Active.Count; i++)
        {
            var d = set.Active[i];
            if (d.Row != row || d.Until <= now) continue;
            if (best is null || IsStrongerHostileGround(row, d, best)) best = d;
        }
        return best;
    }

    static void SyncGroundAilmentPcts(Player player, PlayerDebuffSet set, double now)
    {
        int chill = 0, shock = 0;
        lock (set)
        {
            if (ReferenceEquals(set.GameArea, player.Area))
                foreach (var debuff in set.Active)
                {
                    if (debuff.Until <= now) continue;
                    if (debuff.Row == ChilledGroundBuff)
                        chill = Math.Max(chill, debuff.Stats.GetValueOrDefault(Stat.ActionSpeedMinusPctFromChill));
                    else if (debuff.Row == ShockedGroundBuff)
                        shock = Math.Max(shock, debuff.Stats.GetValueOrDefault(Stat.BaseDamageTakenPlusPctFromShock));
                }
        }
        int shockCap = shock > 0 ? PlayerShockCap(player) : 50;
        chill = Math.Clamp(chill, 0, 30);
        shock = Math.Clamp(shock, 0, shockCap);
        if (player.ElementalAilments.GroundChillPct == chill
            && player.ElementalAilments.GroundShockPct == shock) return;
        var before = player.ElementalAilments.Snapshot(now);
        player.ElementalAilments.SetGroundAilments(chill, shock);
        QueueFlaskAilmentChanges(player, before, player.ElementalAilments.Snapshot(now));
    }

    static int PlayerShockCap(Player player) =>
        (int)Math.Clamp(50L + PlayerStat(player, Stat.ShockMaximumMagnitudePlusPctOnSelf), 0, int.MaxValue);

    static void ReconcilePlayerHinders(Player player, PlayerDebuffSet set, double now)
    {
        PlayerDebuff[] snapshot;
        lock (set)
        {
            if (set.Active.Count == 0) return;
            snapshot = [.. set.Active];
        }
        PlayerDebuff? strongest = null;
        int movement = 0;
        foreach (var debuff in snapshot)
            if (debuff.Row == HinderedBuffRow && debuff.Until > now
                && (debuff.RawHinderStats ?? debuff.Stats).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) is int value
                && (strongest is null || value < movement))
            { strongest = debuff; movement = value; }
        for (int i = 0; i < snapshot.Length; i++)
        {
            var debuff = snapshot[i];
            if (debuff.Row != HinderedBuffRow || debuff.Until <= now) continue;
            var raw = debuff.RawHinderStats ?? debuff.Stats;
            var stats = ReferenceEquals(debuff, strongest) ? raw
                : raw.Where(s => s.Key != Stat.BaseMovementVelocityPlusPct).ToDictionary();
            if (SameStats(debuff.Stats, stats)) continue;
            var next = debuff with { Stats = stats, RawHinderStats = raw };
            lock (set.BuffCommitGate)
            {
                GameArea? area = null;
                bool updated = false;
                lock (set)
                {
                    if (!ReferenceEquals(set.GameArea, player.Area)) return;
                    int idx = FindActiveDebuff(set, debuff, i);
                    if (idx >= 0)
                    {
                        set.Active[idx] = next;
                        area = set.GameArea;
                        set.Revision++;
                        updated = true;
                    }
                }
                if (!updated || area is null) continue;
                area.Buffs.Set(player.Id, BuffRows.Spec(next.Row, next.Caster, stats,
                    double.IsFinite(next.Until) ? next.Until - now : null, next.Instance));
            }
        }
    }

    static void ReconcileActivePlayerCurses(Player player, PlayerDebuffSet set, double now)
    {
        HashSet<ushort>? rows = null;
        lock (set)
        {
            foreach (ushort row in set.ActiveCurses.Keys) (rows ??= []).Add(row);
            foreach (var d in set.Active)
                if (IsPlayerCurseRow(d.Row)) (rows ??= []).Add(d.Row);
        }
        if (rows is null) return;
        foreach (ushort row in rows)
        {
            bool lostTemporalChains = false;
            lock (set.BuffCommitGate)
            {
                GameArea? area;
                PlayerDebuff? winner, previous;
                lock (set)
                {
                    area = set.GameArea;
                    if (area is null || !ReferenceEquals(area, player.Area)) return;
                    winner = StrongestPlayerCurse(set, row, now);
                    set.ActiveCurses.TryGetValue(row, out previous);
                    if (ReferenceEquals(winner, previous)) continue;
                    if (winner is null) set.ActiveCurses.Remove(row);
                    else set.ActiveCurses[row] = winner;
                    set.Revision++;
                }
                if (previous is not null)
                    area.Buffs.Clear(player.Id, previous.Row, previous.Caster, tag: previous.Instance);
                if (winner is null)
                    lostTemporalChains = row == TemporalChainsPlayerBuffRow && previous is not null;
                else
                    area.Buffs.Set(player.Id, BuffRows.Spec(winner.Row, winner.Caster, winner.Stats,
                        double.IsFinite(winner.Until) ? winner.Until - now : null, winner.Instance));
            }
            if (lostTemporalChains) LostTemporalChains(player, now);
        }
    }

    static int CountActivePlayerCurses(Player player, StatMap stats)
    {
        double now = AreaTime(player);
        if (player.PlayerLife == 0 || PlayerCurseImmunityAt(player, now, stats.GetValueOrDefault)
            || player.FlaskGrounds.CurseImmune || WitchbaneImmunityActive(player, now)) return 0;

        HashSet<ushort>? rows = null;
        if (DebuffsOf.TryGetValue(player, out var set))
            lock (set)
            {
                if (ReferenceEquals(set.GameArea, player.Area))
                    foreach (var debuff in set.Active)
                        if (debuff.Until > now && IsPlayerCurseRow(debuff.Row))
                            (rows ??= []).Add(debuff.Row);
            }
        // Map hexes and gear-applied Vulnerability can have a flag without a timed debuff.
        foreach (var (_, _, flag, row) in MapHexes)
            if (stats.GetValueOrDefault(flag) != 0)
                (rows ??= []).Add(row);
        return rows?.Count ?? 0;
    }

    static bool IsStrongerPlayerCurse(ushort row, PlayerDebuff candidate, PlayerDebuff current)
    {
        if (row == TemporalChainsPlayerBuffRow)
        {
            long candidateSlow = TemporalChainsSlow(candidate);
            long currentSlow = TemporalChainsSlow(current);
            if (candidateSlow != currentSlow) return candidateSlow < currentSlow;
            int candidateRate = candidate.Stats.GetValueOrDefault(Stat.BuffTimePassedPlusPctOtherThanTemporalChains);
            int currentRate = current.Stats.GetValueOrDefault(Stat.BuffTimePassedPlusPctOtherThanTemporalChains);
            if (candidateRate != currentRate) return candidateRate < currentRate;
            return candidate.Until > current.Until;
        }
        long candidateStrength = CurseStrength(candidate);
        long currentStrength = CurseStrength(current);
        return candidateStrength != currentStrength
            ? candidateStrength > currentStrength
            : candidate.Until > current.Until;
    }

    static PlayerDebuff? StrongestPlayerCurse(PlayerDebuffSet set, ushort row, double now)
    {
        PlayerDebuff? best = null;
        for (int i = 0; i < set.Active.Count; i++)
        {
            var d = set.Active[i];
            if (d.Row != row || d.Until <= now) continue;
            if (best is null || IsStrongerPlayerCurse(row, d, best)) best = d;
        }
        return best;
    }

    // Held sources such as Doedre's pillar also use this buff row.
    static long TemporalChainsSlow(PlayerDebuff debuff) => debuff.Stats.GetValueOrDefault(Stat.TemporalChainsActionSpeedPlusPctFinal)
        - (long)debuff.Stats.GetValueOrDefault(Stat.ActionSpeedMinusPct);

    static void ReconcileActivePlayerExposures(Player player, PlayerDebuffSet set, double now)
    {
        HashSet<ushort>? rows = null;
        lock (set)
        {
            foreach (ushort row in set.ActiveExposures.Keys) (rows ??= []).Add(row);
            foreach (var d in set.Active)
                if (IsPlayerExposureRow(d.Row)) (rows ??= []).Add(d.Row);
        }
        if (rows is null) return;
        foreach (ushort row in rows)
        {
            lock (set.BuffCommitGate)
            {
                GameArea? area;
                PlayerDebuff? winner, previous;
                lock (set)
                {
                    area = set.GameArea;
                    if (area is null || !ReferenceEquals(area, player.Area)) return;
                    winner = StrongestPlayerExposure(set, row, now);
                    set.ActiveExposures.TryGetValue(row, out previous);
                    if (ReferenceEquals(winner, previous)) continue;
                    if (winner is null) set.ActiveExposures.Remove(row);
                    else set.ActiveExposures[row] = winner;
                    set.Revision++;
                }
                if (previous is not null)
                    area.Buffs.Clear(player.Id, previous.Row, previous.Caster, tag: previous.Instance);
                if (winner is null) continue;
                area.Buffs.Set(player.Id, BuffRows.Spec(winner.Row, winner.Caster, winner.Stats,
                    double.IsFinite(winner.Until) ? winner.Until - now : null, winner.Instance));
            }
        }
    }

    static bool IsStrongerPlayerExposure(PlayerDebuff candidate, PlayerDebuff current)
    {
        long candidateStrength = ExposureStrength(candidate);
        long currentStrength = ExposureStrength(current);
        return candidateStrength != currentStrength
            ? candidateStrength > currentStrength
            : candidate.Until > current.Until;
    }

    static PlayerDebuff? StrongestPlayerExposure(PlayerDebuffSet set, ushort row, double now)
    {
        PlayerDebuff? best = null;
        for (int i = 0; i < set.Active.Count; i++)
        {
            var d = set.Active[i];
            if (d.Row != row || d.Until <= now) continue;
            if (best is null || IsStrongerPlayerExposure(d, best)) best = d;
        }
        return best;
    }

    static long ExposureStrength(PlayerDebuff debuff) => ExposureStatsStrength(debuff.Stats);

    static long ExposureStatsStrength(IReadOnlyDictionary<uint, int> stats)
    {
        long negative = 0;
        foreach (var (_, value) in stats)
            if (value < 0) negative += -(long)value;
        return negative;
    }

    // Non-Temporal-Chains curses rank by total magnitude of their numeric effect stats (excluding boolean flags).
    static long CurseStrength(PlayerDebuff debuff)
    {
        long total = 0;
        foreach (var (key, value) in debuff.Stats)
            if (Math.Abs(value) > 1 || Stats.Name(key) is { } name && !name.StartsWith("you_are_cursed_", StringComparison.Ordinal)
                && !name.StartsWith("cursed_by_", StringComparison.Ordinal))
                total += Math.Abs((long)value);
        return total;
    }

    internal static IReadOnlyDictionary<uint, int>? ActivePlayerCurseStats(Player player, ushort buffRow)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return null;
        double now = AreaTime(player);
        lock (set)
        {
            if (!ReferenceEquals(set.GameArea, player.Area)) return null;
            if (!set.ActiveCurses.TryGetValue(buffRow, out var active)
                || active.Until <= now
                || !ContainsActiveRef(set, active))
                active = StrongestPlayerCurse(set, buffRow, now);
            return active?.Stats;
        }
    }

    static readonly (DamageType Type, uint Stat)[] DebuffDegenStats =
    [
        (DamageType.Physical, Stat.BasePhysicalDamageTakenPerMinute),
        (DamageType.Fire, Stat.BaseFireDamageTakenPerMinute),
        (DamageType.Cold, Stat.BaseColdDamageTakenPerMinute),
        (DamageType.Lightning, Stat.BaseLightningDamageTakenPerMinute),
        (DamageType.Chaos, Stat.BaseChaosDamageTakenPerMinute),
    ];

    /// <summary>The debuffs' degeneration, points a second: each type's <c>base_{type}_damage_taken_per_minute</c> over
    /// a minute, less the player's resistance to it (none for physical; nothing of a type the player is immune to).</summary>
    static void RefreshDebuffDegenerationLocked(Player player, PlayerDebuffSet set)
    {
        double now = AreaTime(player);
        const int maxAttempts = 4;
        Span<double> rates = stackalloc double[5];
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            GameArea? area;
            long revision;
            List<PlayerDebuff>? live = null;
            lock (set)
            {
                if (player.Closed || player.LeavingArea) return;
                area = set.GameArea;
                if (area is null || !ReferenceEquals(area, player.Area))
                {
                    player.Degens[set] = 0;
                    set.SiphonUntil = double.NegativeInfinity;
                    set.DegenerationDirty = false;
                    return;
                }
                revision = set.Revision;
                Dictionary<ushort, int>? groundSlot = null;
                for (int i = 0; i < set.Active.Count; i++)
                {
                    var active = set.Active[i];
                    if (active.Until <= now) continue;
                    if (IsHostileGroundRow(active.Row))
                    {
                        if ((groundSlot ??= []).TryGetValue(active.Row, out int prevIdx))
                        {
                            if (IsStrongerHostileGround(active.Row, active, live![prevIdx]))
                                live[prevIdx] = active;
                            continue;
                        }
                        groundSlot[active.Row] = live?.Count ?? 0;
                    }
                    (live ??= []).Add(active);
                }
            }
            double siphonUntil = double.NegativeInfinity;
            var damage = DamagePacket.Empty;
            if (live is not null)
                for (int s = 0; s < DebuffDegenStats.Length; s++)
                {
                    var (type, stat) = DebuffDegenStats[s];
                    double perMinute = 0;
                    for (int i = 0; i < live.Count; i++)
                    {
                        var active = live[i];
                        if (active.Siphon is not null)
                        {
                            if (s == 0 && active.Stats.GetValueOrDefault(Stat.BaseChaosDamageTakenPerMinute) > 0)
                                siphonUntil = Math.Max(siphonUntil, active.Until);
                            continue;
                        }
                        var values = active.Stats;
                        if (active.RayStages > 0)
                            // A separate Scorching Ray layer per caster: every caster's burn contributes.
                            perMinute += values.GetValueOrDefault(stat);
                        else
                            perMinute += values.GetValueOrDefault(stat) + PercentageDegenerationPerMinute(values,
                                type, player.PlayerMaxLife, player.EnergyShield.Maximum);
                    }
                    if (perMinute <= 0) continue;
                    double rate = perMinute / 60;
                    damage = damage.Add(type, new(rate, rate));
                }
            if (damage.IsZero)
            {
                lock (set)
                {
                    if (player.Closed || player.LeavingArea
                        || !ReferenceEquals(set.GameArea, area) || !ReferenceEquals(area, player.Area)) return;
                    if (set.Revision != revision) continue;
                    set.SiphonUntil = siphonUntil;
                    player.Degens[set] = 0;
                    set.DegenerationDirty = false;
                }
                return;
            }

            // The recovery loop receives mitigated rates. Shift while the original damage types and rates are still
            // available.
            var stats = CharacterPlayerStats(player);
            int Get(uint key) => stats.GetValueOrDefault(key);
            var shifted = PlayerDamageTaken.ShiftOverTime(damage, Get);
            var immune = PlayerImmunities(player, stats);
            rates.Clear();
            foreach (var (type, range) in shifted.Components)
            {
                if (immune.Contains(type)) continue;
                double rate = range.Min;
                if (type != DamageType.Physical)
                {
                    int extraRes = type == DamageType.Chaos
                        ? Get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct) : 0;
                    rate = DamageModel.Mitigate(rate, DamageTakenResistance(player, type) + extraRes,
                        MaxResistance(player, type));
                }
                rates[(int)type] = rate;
            }
            lock (set)
            {
                if (player.Closed || player.LeavingArea
                    || !ReferenceEquals(set.GameArea, area) || !ReferenceEquals(area, player.Area)) return;
                if (set.Revision != revision) continue;
                set.SiphonUntil = siphonUntil;
                player.Degens.Set(set, rates[(int)DamageType.Physical], rates[(int)DamageType.Fire],
                    rates[(int)DamageType.Cold], rates[(int)DamageType.Lightning], rates[(int)DamageType.Chaos]);
                set.DegenerationDirty = false;
            }
            return;
        }
        // Contention exhausted optimistic retries: mark dirty so the next PlayerDebuffsTick retries.
        lock (set) set.DegenerationDirty = true;
    }

    /// <summary>GameEvents.PlayerStatSources: the debuffs on the player add their stats.</summary>
    public static Dictionary<uint, int> PlayerDebuffStats(Player player, Dictionary<uint, int> sources)
    {
        if (DebuffsOf.TryGetValue(player, out var set))
        {
            double now = AreaTime(player);
            List<PlayerDebuff>? live = null;
            lock (set)
            {
                if (set.Active.Count > 0 && ReferenceEquals(set.GameArea, player.Area))
                {
                    Dictionary<ushort, int>? curseSlot = null;
                    Dictionary<ushort, int>? exposureSlot = null;
                    Dictionary<ushort, int>? groundSlot = null;
                    foreach (var debuff in set.Active)
                    {
                        if (debuff.Until <= now) continue;
                        bool isCurse = IsPlayerCurseRow(debuff.Row);
                        if (isCurse)
                        {
                            if ((curseSlot ??= []).TryGetValue(debuff.Row, out int prevIdx))
                            {
                                if (IsStrongerPlayerCurse(debuff.Row, debuff, live![prevIdx]))
                                    live[prevIdx] = debuff;
                                continue;
                            }
                            curseSlot[debuff.Row] = live?.Count ?? 0;
                        }
                        else if (IsPlayerExposureRow(debuff.Row))
                        {
                            if ((exposureSlot ??= []).TryGetValue(debuff.Row, out int prevIdx))
                            {
                                if (IsStrongerPlayerExposure(debuff, live![prevIdx]))
                                    live[prevIdx] = debuff;
                                continue;
                            }
                            exposureSlot[debuff.Row] = live?.Count ?? 0;
                        }
                        else if (IsHostileGroundRow(debuff.Row))
                        {
                            if ((groundSlot ??= []).TryGetValue(debuff.Row, out int prevIdx))
                            {
                                if (IsStrongerHostileGround(debuff.Row, debuff, live![prevIdx]))
                                    live[prevIdx] = debuff;
                                continue;
                            }
                            groundSlot[debuff.Row] = live?.Count ?? 0;
                        }
                        (live ??= []).Add(debuff);
                    }
                }
            }
            if (live is not null)
            {
                bool protectElementalResistance =
                    sources.GetValueOrDefault(Stat.ElementalResistanceCannotBeLoweredByCurses) != 0;
                foreach (var debuff in live)
                {
                    bool isCurse = IsPlayerCurseRow(debuff.Row);
                    bool unaffected = isCurse && PlayerUnaffectedByCurse(player, sources.GetValueOrDefault, debuff.Row);
                    foreach (var (name, value) in debuff.Stats)
                    {
                        if (isCurse && name == Stat.BaseDealNoDamage && debuff.Row != PacifyPlayerBuffRow) continue;
                        if (unaffected && !IsCurseFlagStat(name)) continue;
                        if (isCurse && protectElementalResistance && value < 0 && name is Stat.BaseResistAllElementsPct
                            or Stat.BaseFireDamageResistancePct or Stat.BaseColdDamageResistancePct
                            or Stat.BaseLightningDamageResistancePct)
                            continue;
                        if (debuff.Row == ChilledGroundBuff && name == Stat.ActionSpeedMinusPctFromChill
                            || debuff.Row == ShockedGroundBuff && name == Stat.BaseDamageTakenPlusPctFromShock)
                            sources[name] = Math.Max(sources.GetValueOrDefault(name), value);
                        else
                            sources[name] = sources.GetValueOrDefault(name) + value;
                    }
                }
            }
        }
        if (sources.GetValueOrDefault(Stat.SelfDebilitated) > 0)
            foreach (var (key, value) in DebilitateStats)
                sources[key] = Math.Min(value, sources.GetValueOrDefault(key));
        return sources;
    }
}

using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    // The taunted buff (BuffDefinitions 408) is IsRecovery (+0x7c), so 0x1c1 carries one u32 per GrantedStats entry
    // (taunt_target_id, is_taunted; reader 0x141fe6090): the taunter and 1.
    static IReadOnlyList<uint> TauntedBuffValues(uint taunter) => [taunter, 1];

    /// <summary><c>impaled_debuff</c> (<c>BuffDefinitions</c> row 1217).</summary>
    public const ushort ImpaledBuffRow = 1217;

    /// <summary>How long the player's taunts last: 3 s (wiki Taunt; the Basalt Flask's reminder text), raised by
    /// taunt_duration_+%.</summary>
    public static double TauntSeconds(Func<uint, int> get) =>
        FlaskGrounds.TauntSeconds * Math.Max(0, 1 + get(Stat.TauntDurationPlusPct) / 100.0);

    /// <summary>Taunts the hostile living monsters within <paramref name="radius"/> cells of <paramref name="at"/> for
    /// <paramref name="seconds"/> (a warcry, a Basalt Flask); a new taunt replaces the player's old one on a monster (wiki
    /// Taunt: "you can replace your own taunts"). The enemy-debuff step shows it and takes it off. In the area's frame;
    /// the number taunted.</summary>
    public static int TauntLocked(Player player, (int X, int Y) at, int radius, double now, double seconds,
        bool fromWarcry = false) =>
        TauntLocked(player, at, radius, now, seconds, intimidate: false, stunDurationPct: 0, fromWarcry: fromWarcry);

    static int TauntLocked(Player player, (int X, int Y) at, int radius, double now, double seconds,
        bool intimidate, int stunDurationPct, bool fromWarcry = false)
    {
        if (!CurrentGameWork || player.PlayerLife == 0 || seconds <= 0) return 0;
        int taunted = 0;
        foreach (var m in player.Area.Monsters.Values)
        {
            if (Dist(m.Walk.Position(now), at) > radius || !ApplyPlayerTauntLocked(player, m, now, seconds)) continue;
            taunted++;
            if (fromWarcry) MarkWarcryTaunted(m, player.Id, m.TauntedUntil);
            if (intimidate) ApplyPlayerIntimidateLocked(player, m, now, m.TauntedUntil, stunDurationPct);
        }
        return taunted;
    }

    static bool ApplyPlayerTauntLocked(Player player, SpawnedMonster target, double now, double seconds)
    {
        if (player.PlayerLife == 0 || seconds <= 0 || target.Dead || target.Life == 0 || !target.Hostile
            || target.Effects[Stat.CannotBeTaunted] != 0) return false;
        if (target.TauntingPlayerId is uint previous && previous != player.Id)
            ClearPlayerTauntLocked(player.Area, target.ObjectId, target, previous);
        ClearWarcryTaunted(target);
        target.TauntedUntil = now + seconds / target.RecipientDebuffRate;
        target.TauntingPlayerId = player.Id;
        target.TakenFromPlayer = target.TakenFromPlayer with
        {
            All = ActorScale.Saturate((long)player.EnemyDebuffs.TauntedDamageTakenPct
                + ConsecratedEnemyDamageTaken(player, target.ObjectId))
        };
        target.PresentationChanged?.Invoke();
        var stats = StatSourceValues(player);
        int life = stats.GetValueOrDefault(Stat.LifeGainedOnTauntingEnemy);
        if (life > 0 && !LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault))
        {
            var leech = LeechOf(player);
            uint before = player.PlayerLife;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, life, ref leech.LifeInstantCarry, minimum: 1);
            leech.InstantLifeChanged |= player.PlayerLife != before;
        }
        int chance = stats.GetValueOrDefault(Stat.ChanceToGainEnduranceChargeWhenYouTauntEnemyPct);
        if (RandomRolls.Chance(chance, 100, AreaRng(player)))
            ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Endurance, 1, "taunt"));
        return true;
    }

    static bool TauntPreventsAttackEvasion(Player attacker, SpawnedMonster target, double now)
    {
        return target.TauntedUntil > now && target.TauntingPlayerId is uint source
            && TauntingPlayer(attacker, source) is { } taunter
            && PlayerStat(taunter, Stat.EnemiesTauntedByYouCannotEvadeAttacks) != 0;
    }

    static Player? TauntingPlayer(Player viewer, uint source)
    {
        var taunter = source == viewer.Id ? viewer : viewer.Instance.Player(source);
        return taunter is { PlayerLife: > 0, Closed: false, LeavingArea: false }
            && ReferenceEquals(taunter.Area, viewer.Area) ? taunter : null;
    }

    static double BringTheBattleFactor(Player viewer, SpawnedMonster attacker, uint target, double now)
    {
        if (attacker.TauntedUntil <= now || attacker.TauntingPlayerId is not uint source || source == target
            || TauntingPlayer(viewer, source) is not { } taunter)
            return 1;
        int lessDamage = PlayerStat(taunter, Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget);
        return Math.Clamp(1 + lessDamage / 100d, 0, 1);
    }

    static void ClearPlayerTauntLocked(GameArea area, uint id, SpawnedMonster target, uint source)
    {
        if (target.TauntBuff != 0) area.Buffs.Clear(id, FlaskGrounds.TauntedBuffRow, source);
        target.TauntBuff = 0;
        target.TauntingPlayerId = null;
        target.TauntedUntil = double.NegativeInfinity;
    }

    static int StepPlayerTauntLocked(Player viewer, uint id, SpawnedMonster target, double now, int[] counts)
    {
        if (target.TauntingPlayerId is not uint source) return 0;
        if (target.TauntedUntil <= now || target.Dead || target.Life == 0 || !target.Hostile
            || TauntingPlayer(viewer, source) is not { } taunter)
        {
            if (target.TauntBuff != 0) counts[1]++;
            ClearPlayerTauntLocked(viewer.Area, id, target, source);
            return 0;
        }
        if (target.TauntBuff == 0 || target.TauntShownUntil != target.TauntedUntil)
        {
            target.TauntShownUntil = target.TauntedUntil;
            target.TauntBuff = 1;
            viewer.Area.Buffs.Set(id, new(FlaskGrounds.TauntedBuffRow, source, Values: TauntedBuffValues(source),
                U68: Buff.Seconds((target.TauntedUntil - now) * target.RecipientDebuffRate)));
            counts[0]++;
        }
        return taunter.EnemyDebuffs.TauntedDamageTakenPct;
    }

    /// <summary>This player's Yoke of Suffering value on a monster, as their enemy-debuff step sets it (0 while they do
    /// not wear it, are dead or the monster is not a living enemy): only their own entry changes.</summary>
    public static void KeepPerAilmentTypeTakenLocked(Player player, SpawnedMonster m, int value) =>
        m.SetSourceValue(player.Id, PerAilmentTypeTaken, value);

    /// <summary>A leaving player's per-source values come off the instance's monsters (SpawnedMonster.ForgetSource);
    /// the other participants' stay.</summary>
    public static void ForgetSourceValues(Player player)
    {
        if (DebuffStepsOf.TryGetValue(player, out var steps)) steps.ClearNearbyChills();
        ForgetAscendancyBuffs(player);
        double now = AreaTime(player);
        foreach (var m in player.Area.Monsters.Values) Forget(m);
        foreach (var m in player.Area.DormantMonsters.Values) Forget(m);

        void Forget(SpawnedMonster m)
        {
            m.ForgetSource(player.Id);
            RemovePhysicalEnemyAuras(m, player);
            ForgetMalignantMadnessSource(player, m, now);
            RemovePassiveEnemyAuraStats(m, player.Id);
            if (SetPlayerTakenDebuffs(m, player.Id, 0, 0, out int maxElem, out int maxCons))
            {
                int tauntAll = m.TauntingPlayerId is uint taunterId && m.TauntedUntil > now
                    && TauntingPlayer(player, taunterId) is { } taunter ? taunter.EnemyDebuffs.TauntedDamageTakenPct : 0;
                m.TakenFromPlayer = (tauntAll + maxCons, maxElem, m.TakenFromPlayer.Physical);
            }
            if (SetNearbyAsh(m, player.Id, false)) PresentCoveredInAshLocked(player.Area, m.ObjectId, m, now);
            if (m.TauntingPlayerId == player.Id)
            {
                ClearPlayerTauntLocked(player.Area, m.ObjectId, m, player.Id);
                ClearWarcryTauntedBy(m, player.Id);
                m.PresentationChanged?.Invoke();
            }
            for (int i = 0; i < ExposureTypes.Length; i++)
                if (SetNearbyExposure(m, i, player.Id, 0, out _))
                    PresentElementExposureLocked(player.Area, m.ObjectId, m, i, now);
            if (m is { Hostile: true, Dead: false, Life: > 0 })
            {
                int tauntedTaken = m.TauntingPlayerId is uint taunterId && m.TauntedUntil > now
                    && TauntingPlayer(player, taunterId) is { } taunter ? taunter.EnemyDebuffs.TauntedDamageTakenPct : 0;
                m.TakenFromPlayer.All = ActorScale.Saturate((long)tauntedTaken
                    + ConsecratedEnemyDamageTaken(player, m.ObjectId, excluding: player));
            }
        }
    }

    // A nearby presentation (StatPresentations) steps the player's debuffs on the monsters that changed.
    public static Task TickPassiveAuras(Player player) =>
        EnemyDebuffsTick(player, AreaTime(player));

    // The player's debuffs on monsters, by event. A monster is stepped when something names it: it walked into or out of
    // one of the player's enemy-aura zones (EnemyAuraZones), a debuff was put on it (SpawnedMonster.PresentationChanged),
    // one of its debuffs ends (its own wake on the area's timers), or it died. A change of the player's own side (an
    // aura, its radius or values, a curse aura, the player dying) steps every monster once.
    //
    // What a step shows: a taunt the taunted buff (408) for its time left, gone when it ends, the monster dies or the
    // player dies (wiki: a taunt ends when its source dies); his hits' Intimidate, Unnerve, Crush, Maim, Hinder, Exposure
    // and Withered the same way; each enemy aura of his passives (elemental damage taken, Born under
    // Fire's conversion) on every hostile living monster in its zone while he lives; Pride's own enemy aura (BuffDefinitions 1331)
    // with the ramp each monster keeps while it stays inside; his curse auras (Blasphemy). Each monster then keeps the
    // increased damage taken they give (SpawnedMonster.TakenFromPlayer), which its hits and burns read. The blind auras
    // (SaboteurBlind, Physical Aegis) follow their zones' members.
    sealed class DebuffSteps(Player player)
    {
        public readonly Lock Gate = new();
        public int Scope;
        public bool Stepped, HadCursedCorpses, HadSurveillanceTotems;
        public readonly HashSet<uint> Changed = [];
        public readonly Dictionary<uint, SpawnedMonster> NearbyChills = [];
        // Nearby chill writes to monsters that survive reload. The previous generation can clear its own aura even
        // after the replacement has applied a new one for the same player.
        public readonly ulong ChillSource = 1UL << 63
            | (((ulong)(CombatLifetime?.Generation ?? 0) & 0x7fff_ffffUL) << 32) | player.Id;
        // Each monster's next timed change on the area's timers (the earliest one asked for).
        public readonly Dictionary<uint, double> Wakes = [];

        public void RemoveNearbyChill(SpawnedMonster target, double now)
        {
            target.Ailments.RemoveAura(MonsterElementalAilments.Kind.Chill, ChillSource);
            EndGlacialCageAuraChill(target, player.Id, ChillSource, now);
        }

        public void ClearNearbyChills()
        {
            double now = AreaTime(player);
            foreach (var target in NearbyChills.Values) RemoveNearbyChill(target, now);
            NearbyChills.Clear();
        }
    }
    static readonly Store<Player, DebuffSteps> DebuffStepsOf = new();
    static readonly RuleTable<GameArea, Dictionary<uint, uint>> MarkTargets = new();
    sealed class MarkHistory(GameArea area)
    {
        public readonly GameArea Area = area;
        public readonly HashSet<SpawnedMonster> Targets = [];
    }
    static readonly RuleTable<Player, MarkHistory> MarkHistories = new();

    internal static IDisposable CleanupNearbyChills() => new NearbyChillCleanup(InstallAscendancyBuffs());

    sealed class NearbyChillCleanup(IDisposable ascendancyBuffs) : IDisposable
    {
        public void Dispose()
        {
            ascendancyBuffs.Dispose();
            foreach (var (player, steps) in DebuffStepsOf)
            {
                var area = player.Area;
                if (area.Driven && !area.Owned) area.Defer(_ => steps.ClearNearbyChills());
                else steps.ClearNearbyChills();
            }
        }
    }

    static void TrackMarkTarget(Player caster, SpawnedMonster marked, bool trackTimeline, double now)
    {
        var targets = MarkTargets.GetOrCreateValue(caster.Area);
        targets.TryGetValue(caster.Id, out uint previousId);
        targets[caster.Id] = marked.ObjectId;
        if (!MarkHistories.TryGetValue(caster, out var history) || !ReferenceEquals(history.Area, caster.Area))
        {
            if (!trackTimeline) return;
            MarkHistories.AddOrUpdate(caster, history = new(caster.Area));
            if (caster.Area.Monsters.GetValueOrDefault(previousId) is { HasCurses: true } previous)
                history.Targets.Add(previous);
        }
        if (!trackTimeline || (caster.IncomingAilments.Idle && !caster.ElementalAilments.HasIgnites))
        {
            foreach (var target in history.Targets)
                target.Curses.ForgetMarkPeriods(caster.Id, now);
            history.Targets.Clear();
            if (!trackTimeline) return;
        }
        history.Targets.Add(marked);
    }

    static SpawnedMonster? ActiveMarkTarget(Player player, double now)
    {
        var marked = IndexedMarkTarget(player, now);
        return marked is { Hostile: true, Dead: false, Life: > 0, HasCurses: true }
            && marked.Curses.HasMark(player.Id, now) ? marked : null;
    }

    static SpawnedMonster? IndexedMarkTarget(Player player, double now)
    {
        var area = player.Area;
        var targets = MarkTargets.GetOrCreateValue(area);
        if (!targets.TryGetValue(player.Id, out uint id))
        {
            // Recover marks already in the area after a module reload.
            foreach (var (key, m) in area.Monsters)
                if (m.HasCurses && m.Curses.HasMark(player.Id, now))
                {
                    id = key;
                    break;
                }
            targets[player.Id] = id;
        }
        return area.Monsters.GetValueOrDefault(id);
    }

    static List<(SpawnedMonster Target, double From, double Until)> FocalPointMarkPeriods(Player player, double from, double until)
    {
        List<(SpawnedMonster Target, double From, double Until)> periods = [];
        var indexed = IndexedMarkTarget(player, from);
        if (MarkHistories.TryGetValue(player, out var history) && ReferenceEquals(history.Area, player.Area))
        {
            if (indexed is { HasCurses: true }) history.Targets.Add(indexed);
            history.Targets.RemoveWhere(target => !Collect(target));
        }
        else if (indexed is { HasCurses: true })
            Collect(indexed);
        return periods;

        bool Collect(SpawnedMonster target)
        {
            if (!target.Hostile) return false;
            double diedAt = target.Dead || target.Life == 0
                ? target.LastLifeEndedAt ?? from : double.PositiveInfinity;
            bool pending = false;
            foreach (var (start, end) in target.Curses.MarkPeriods(player.Id, from))
            {
                double finish = Math.Min(end, diedAt);
                if (finish <= from) continue;
                pending |= finish > until;
                if (start < until && finish > start) periods.Add((target, start, finish));
            }
            target.Curses.ForgetMarkPeriods(player.Id, until);
            return pending;
        }
    }

    /// <summary>Something about the monster's debuffs changed (a debuff put on it, a zone entered or left, its death): it
    /// is stepped with the player's next nearby presentation.</summary>
    public static void MonsterDebuffsChanged(Player player, uint id)
    {
        var steps = DebuffStepsOf.GetValue(player, static owner => new(owner));
        lock (steps.Gate) steps.Changed.Add(id);
        PresentNearby(player);
    }

    // The zones of the player's auras on enemies: an aura's by its definition (a BuffDefinitions row), the others past the
    // rows, a curse aura's by its skill.
    const ZoneKind EnemyAuraZones = ZoneKind.EnemyAuras;
    const uint FleshZone = 0x10000, BlindZone = 0x10001, AegisBlindZone = 0x10002, DoryaniZone = 0x10003, CurseZone = 0x20000;
    const uint NearbyChillZone = 0x10004, NearbyFireExposureZone = 0x10005, NearbyColdExposureZone = 0x10006,
        NearbyLightningExposureZone = 0x10007, RamakoZone = 0x10008, SettlingAshZone = 0x10009, ChampionTauntZone = 0x1000A,
        FortifyTakenZone = 0x1000B, OriginalSinZone = 0x1000C, PresenceZone = 0x1000D, MaddeningPresenceZone = 0x1000E;
    static readonly uint[] NearbyExposureZones = [NearbyFireExposureZone, NearbyColdExposureZone, NearbyLightningExposureZone];
    const int OriginalSinAuraTemplate = 280, OriginalSinAuraRadius = 60;
    const uint TyrantCrownZone = 0x1000E;
    const string TyrantCrownResistance = "tyrant_crown_resistance";
    const string OriginalSinZeroChaosResistance = "original_sin_zero_chaos_resistance";
    const string FortifyPhysicalTaken = "nearby_enemies_physical_damage_taken_+%_per_2fortification_on_you";
    const string SurveillanceDamageTaken = "near_live_totem_damage_taken";

    sealed class NearbyElementExposures
    {
        public readonly Dictionary<uint, int>[] BySource = [[], [], []];
        public readonly int[] Strongest = new int[3];
        public bool Empty => BySource[0].Count == 0 && BySource[1].Count == 0 && BySource[2].Count == 0;
    }
    static readonly RuleTable<SpawnedMonster, NearbyElementExposures> NearbyExposuresOf = new();

    static int ExposureIndex(DamageType type) => type switch
    {
        DamageType.Fire => 0,
        DamageType.Cold => 1,
        DamageType.Lightning => 2,
        _ => -1,
    };

    internal static int NearbyExposureOn(SpawnedMonster target, DamageType type)
    {
        int index = ExposureIndex(type);
        return index >= 0 && NearbyExposuresOf.TryGetValue(target, out var exposure) ? exposure.Strongest[index] : 0;
    }

    static bool SetNearbyExposure(SpawnedMonster target, int index, uint source, int value, out bool newlyApplied)
    {
        newlyApplied = false;
        if (!NearbyExposuresOf.TryGetValue(target, out var exposure))
        {
            if (value == 0) return false;
            exposure = NearbyExposuresOf.GetOrCreateValue(target);
        }
        var map = exposure.BySource[index];
        int previous = map.GetValueOrDefault(source);
        if (previous == value) return false;
        if (previous == 0 && value < 0) newlyApplied = true;
        if (value == 0) map.Remove(source);
        else map[source] = value;
        if (map.Count == 0)
        {
            exposure.Strongest[index] = 0;
            if (exposure.Empty) NearbyExposuresOf.Remove(target);
        }
        else if (value < exposure.Strongest[index]) exposure.Strongest[index] = value;
        else if (previous == exposure.Strongest[index]) exposure.Strongest[index] = map.Values.Min();
        return true;
    }

    static void PresentElementExposureLocked(GameArea area, uint id, SpawnedMonster target, int index, double now, int[]? counts = null)
    {
        ushort row = ExposureBuffRows[index];
        bool living = !target.Dead && target.Life > 0 && target.Hostile;
        bool immune = target.Effects[Stat.ImmuneToExposure] != 0;
        if (!living) NearbyExposuresOf.Remove(target);
        if (!living || target.ExposureUntil[index] <= now)
        {
            target.ExposureUntil[index] = double.NegativeInfinity;
            EndExposureLocked(target, ExposureTypes[index]);
        }
        int nearby = NearbyExposuresOf.TryGetValue(target, out var ex) ? ex.Strongest[index] : 0;
        if (index == 0) nearby = Math.Min(nearby, PyroclastExposure(target, now));
        double until = immune ? double.NegativeInfinity : nearby < 0
            ? double.PositiveInfinity : target.ExposureUntil[index];
        bool shown = target.ExposureBuff[index] != 0;
        if (shown && target.ExposureShownUntil[index] == until) return;
        if (until <= now)
        {
            if (!shown) return;
            area.Buffs.Clear(id, row);
            target.ExposureBuff[index] = 0;
            if (counts is not null) counts[1]++;
            return;
        }
        target.ExposureBuff[index] = 1;
        target.ExposureShownUntil[index] = until;
        area.Buffs.Set(id, new(row, U68: double.IsFinite(until) ? Buff.Seconds(until - now) : null));
        if (counts is not null) counts[0]++;
    }

    // Settling Ash ("Cover nearby enemies in Ash if you haven't moved in the past 2 seconds"): tracked per source
    // so moving away or leaving clears only this aura and preserves any timed hit Covered in Ash.
    static readonly RuleTable<SpawnedMonster, HashSet<uint>> NearbyAshSourcesOf = new();

    internal static bool HasNearbyAsh(SpawnedMonster target) =>
        NearbyAshSourcesOf.TryGetValue(target, out var sources) && sources.Count > 0;

    static bool SetNearbyAsh(SpawnedMonster target, uint source, bool active)
    {
        if (!NearbyAshSourcesOf.TryGetValue(target, out var sources))
        {
            if (!active) return false;
            sources = NearbyAshSourcesOf.GetOrCreateValue(target);
        }
        bool changed = active ? sources.Add(source) : sources.Remove(source);
        if (sources.Count == 0) NearbyAshSourcesOf.Remove(target);
        return changed;
    }

    static void PresentCoveredInAshLocked(GameArea area, uint id, SpawnedMonster target, double now, int[]? counts = null)
    {
        bool living = !target.Dead && target.Life > 0 && target.Hostile;
        if (!living)
        {
            NearbyAshSourcesOf.Remove(target);
            target.CoveredInAshUntil = double.NegativeInfinity;
        }
        else if (target.CoveredInAshUntil <= now) target.CoveredInAshUntil = double.NegativeInfinity;
        double until = !living ? double.NegativeInfinity
            : HasNearbyAsh(target) ? double.PositiveInfinity : target.CoveredInAshUntil;
        bool shown = target.CoveredInAshBuff != 0;
        if (shown && target.CoveredInAshShownUntil == until) return;
        if (until <= now)
        {
            if (!shown) return;
            area.Buffs.Clear(id, CoveredInAshBuffRow);
            target.CoveredInAshBuff = 0;
            if (counts is not null) counts[1]++;
            return;
        }
        target.CoveredInAshBuff = 1;
        target.CoveredInAshShownUntil = until;
        area.Buffs.Set(id, new(CoveredInAshBuffRow, U68: double.IsFinite(until) ? Buff.Seconds(until - now) : null));
        if (counts is not null) counts[0]++;
    }

    // Non-stacking passive enemy aura stats applied into m.Effects (Void Beacon cold/chaos res & -100% life regen,
    // Like Clockwork -10% cooldown recovery, Frigid Wake -10% chilled hit dmg, Withering Presence -15% hindered DoT,
    // Augury of Penitence -8% elemental dmg dealt, Overwhelm -30 crit multiplier, One Step Ahead 90% enemy action speed cap).
    // ElementalDamageTakenPlusPct
    // stays in m.TakenFromPlayer.Elemental so it is never double-counted.
    const string PassiveEnemyAuraTempKey = "passive-enemy-auras";

    sealed class PassiveAuraMonsterState
    {
        public readonly Dictionary<uint, Dictionary<uint, int>> BySource = [];
        public Dictionary<uint, int>? Applied;
    }
    static readonly RuleTable<SpawnedMonster, PassiveAuraMonsterState> PassiveAuraStatsOf = new();

    sealed class PlayerTakenDebuffState
    {
        public readonly Dictionary<uint, (int Elemental, int Consecrated)> BySource = [];
    }
    static readonly RuleTable<SpawnedMonster, PlayerTakenDebuffState> PlayerTakenDebuffsOf = new();

    static bool SetPlayerTakenDebuffs(SpawnedMonster target, uint source, int elemental, int consecrated,
        out int maxElemental, out int maxConsecrated)
    {
        if (!PlayerTakenDebuffsOf.TryGetValue(target, out var state))
        {
            if (elemental == 0 && consecrated == 0)
            {
                maxElemental = 0;
                maxConsecrated = 0;
                return false;
            }
            state = PlayerTakenDebuffsOf.GetOrCreateValue(target);
        }
        bool changed;
        if (elemental == 0 && consecrated == 0)
            changed = state.BySource.Remove(source);
        else
        {
            var next = (elemental, consecrated);
            changed = !state.BySource.TryGetValue(source, out var prev) || prev != next;
            if (changed) state.BySource[source] = next;
        }
        maxElemental = 0;
        maxConsecrated = 0;
        if (state.BySource.Count == 0)
        {
            PlayerTakenDebuffsOf.Remove(target);
            return changed;
        }
        foreach (var entry in state.BySource.Values)
        {
            if (entry.Elemental > maxElemental) maxElemental = entry.Elemental;
            if (entry.Consecrated > maxConsecrated) maxConsecrated = entry.Consecrated;
        }
        return changed;
    }

    static void SetPassiveEnemyAuraStats(SpawnedMonster target, uint source, Dictionary<uint, int>? stats)
    {
        if (stats is null || stats.Count == 0)
        {
            RemovePassiveEnemyAuraStats(target, source);
            return;
        }
        var state = PassiveAuraStatsOf.GetOrCreateValue(target);
        if (state.BySource.TryGetValue(source, out var existing) && SameStatDict(existing, stats)) return;
        state.BySource[source] = stats;
        RecomputePassiveEnemyAuraStats(target, state);
    }

    static void RemovePassiveEnemyAuraStats(SpawnedMonster target, uint source)
    {
        if (!PassiveAuraStatsOf.TryGetValue(target, out var state) || !state.BySource.Remove(source)) return;
        if (state.BySource.Count == 0)
        {
            PassiveAuraStatsOf.Remove(target);
            target.RemoveTemporaryStats(PassiveEnemyAuraTempKey);
            target.SetAuraLifeReservation(0);
            return;
        }
        RecomputePassiveEnemyAuraStats(target, state);
    }

    static void RecomputePassiveEnemyAuraStats(SpawnedMonster target, PassiveAuraMonsterState state)
    {
        var merged = new Dictionary<uint, int>();
        foreach (var src in state.BySource.Values)
            foreach (var (key, value) in src)
            {
                if (!merged.TryGetValue(key, out int cur)) merged[key] = value;
                else if (value < 0 || cur < 0) merged[key] = Math.Min(cur, value);
                else merged[key] = Math.Max(cur, value);
            }
        if (state.Applied is not null && SameStatDict(state.Applied, merged)) return;
        state.Applied = merged;
        if (merged.Count == 0) target.RemoveTemporaryStats(PassiveEnemyAuraTempKey);
        else target.SetTemporaryStats(PassiveEnemyAuraTempKey, merged);
        target.SetAuraLifeReservation(merged.GetValueOrDefault(Stat.LifeReservedByStatPct));
    }

    static bool SameStatDict(Dictionary<uint, int> a, Dictionary<uint, int> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (key, value) in a)
            if (!b.TryGetValue(key, out int other) || other != value) return false;
        return true;
    }

    // Ramako, Sun's Light: while stationary, nearby enemies' Fire Resistance against Damage over Time is -20%
    // (0% in Hardmode). Stored with an offset so 0% stays distinct from SetSourceValue's 0-removal.
    const int RamakoResistOffset = 1_000_000;
    const string RamakoFireDotResistKey = "ramako_nearby_enemies_fire_dot_resist";

    internal static int? RamakoFireDotResistance(SpawnedMonster m)
    {
        if (!m.HasSourceValues) return null;
        int? lowest = null;
        foreach (var (_, encoded) in m.SourceValues(RamakoFireDotResistKey))
        {
            int v = encoded - RamakoResistOffset;
            if (lowest is null || v < lowest.Value) lowest = v;
        }
        return lowest;
    }

    // Doryani's Prototype: while its wearer lives, the hostile monsters in its aura keep his capped lightning resistance
    // (EnemyDebuffsTick sets it; MonsterHitResistance replaces their own with it). 60 cells (6 metres) is the retail
    // aura's reach. Stored with an offset so a 0% wearer resistance stays distinct from SetSourceValue's 0-removal.
    const int DoryaniAuraRadius = 60;
    const int DoryaniResistOffset = 1_000_000;
    const string LightningResistEqualsYours = "nearby_enemies_lightning_resist_equal_to_yours";

    // The player's own side of the step: what every monster's step reads. Its Hash changes when any of it does.
    sealed record EnemyDebuffScope(bool Alive, IReadOnlyList<PassiveBuffAuras.Aura> Auras, ushort? PrideBuff, (int Min, int Max) PrideValues,
        int FleshRadius, int FleshPhysical, int? LightningEquals, bool ZeroChaosResistance,
        int? RamakoFireDotResist, bool SettlingAsh, int ChampionTauntRadius,
        int PerAilmentType, CurseAura[] Curses, IReadOnlyDictionary<uint, int>? CurseStats, uint[] CursedCorpses, bool MarkBlind,
        IReadOnlyDictionary<ushort, double>? Impurities, IReadOnlyDictionary<uint, int>? ChillStats, int ChillRadius,
        (int Fire, int Cold, int Lightning) NearbyExposures,
        int TotemDamageTaken, TotemState.Totem[] SurveillanceTotems, int FortifyDamageTaken, bool TrackPresence,
        int TyrantResistance, int Hash);

    static void AddHelmetEnemyAura(Player player, List<PassiveBuffAuras.Aura> auras,
        int template, string name, ushort definition, int radius, int[] targets)
    {
        if (ItemsOf(player).Items(PlayerInventories.Helmet) is not [var helmet, ..]
            || helmet.Item.Rarity != ItemRarity.Unique || IsInactive(player, helmet.Id)) return;
        var stats = ItemModStats.AuraModifierValues(helmet.Item, ItemsFor(player).Mods, template);
        if (stats.Count > 0) auras.Add(new(template, name, definition, radius, targets, stats));
    }

    static bool GarbPreventsMonsterCritical(Player viewer, SpawnedMonster attacker, double now)
    {
        if (!attacker.Hostile || !double.IsFinite(now)) return false;
        var at = attacker.Walk.Position(now);
        if (Reaches(viewer)) return true;
        if (viewer.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(viewer.Id))
                if (Reaches(peer)) return true;
        return false;

        bool Reaches(Player wearer) => ReferenceEquals(wearer.Area, viewer.Area)
            && Dist(at, wearer.Walk.Position(now)) <= GarbCriticalRadius
            && HasActiveGarbAura(wearer, GarbCriticalTemplate);
    }

    const int GarbCriticalRadius = 60;

    static EnemyDebuffScope PrepareEnemyDebuffs(Player player, double now, IReadOnlyList<PassiveBuffAuras.Aura> current,
        ushort[] currentNodes, bool hardMode, DebuffSteps steps)
    {
        var auras = current.Where(a => a.Template != PassiveBuffAuras.BlindTemplate
            && a.Template != OccultistNearbyChilledTemplate
            && a.Template != ChampionNearbyTauntedTemplate).ToList();
        int? blindRadius = PassiveBuffAuras.BlindRadius(current);
        int passiveChillRadius = current.Where(a => a.Template == OccultistNearbyChilledTemplate && a.Radius > 0)
            .Select(a => a.Radius).DefaultIfEmpty().Max();
        int championTauntRadius = current.Where(a => a.Template == ChampionNearbyTauntedTemplate && a.Radius > 0)
            .Select(a => a.Radius).DefaultIfEmpty().Max();
        var playerStats = CharacterPlayerStats(player);
        // The influenced blind and unique intimidate BuffTemplates use 35 and 25 cells respectively;
        // Rage Mastery's nearby_enemies_are_intimidated_while_you_have_rage uses 60 cells (6 metres).
        if (StatOf(playerStats, Stat.VirtualNearbyEnemiesAreBlinded) > 0
            || LocalBlindWeapon(ActiveMainHand(player)) || LocalBlindWeapon(ActiveOffHand(player)))
            blindRadius = Math.Max(blindRadius ?? 0, 35);
        bool LocalBlindWeapon((Item Item, ItemCatalog.BaseType? Type)? hand) => hand is { Item.Rarity: ItemRarity.Unique } held
            && ItemModStats.ModifierStatValue(held.Item, ItemsFor(player).Mods, Stat.LocalDisplayNearbyEnemiesAreBlinded) > 0;
        int intimidateRadius = StatOf(playerStats, Stat.VirtualNearbyEnemiesAreIntimidated) > 0 ? 25 : 0;
        if (StatOf(playerStats, Stat.NearbyEnemiesAreIntimidatedWhileYouHaveRage) > 0
            && StatOf(playerStats, Stat.CurrentRage) > 0)
            intimidateRadius = Math.Max(intimidateRadius, 60);
        if (intimidateRadius > 0)
            auras.Add(new(0, "NearbyEnemiesAreIntimidatedUnique__1", IntimidatedBuffRow, intimidateRadius, [3], []));
        if (DynamicScalingStats.NearbyUnnerveRadius(playerStats) is int unnerveRadius and > 0)
            auras.Add(new(0, "NearbyEnemiesAreUnnervedUnique__1", UnnervedBuffRow, unnerveRadius, [3], []));
        bool alive = player.PlayerLife > 0;
        int crushRage = playerStats.GetValueOrDefault(Stat.NearbyEnemiesAreCrushedWhileYouHaveXRage);
        if (alive && crushRage > 0 && playerStats.GetValueOrDefault(Stat.CurrentRage) >= crushRage)
            auras.Add(new(0, "EnemiesCrushedWithRage", CrushedBuffRow, 30, [3], []));
        bool statNearbyChill = playerStats.GetValueOrDefault(Stat.NearbyEnemiesAreChilled) != 0
            || playerStats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemiesAreChilled) != 0;
        int chillRadius = Math.Max(statNearbyChill ? 30 : 0, passiveChillRadius);
        bool nearbyChill = alive && chillRadius > 0;
        int tyrantResistance = alive && ActiveUniqueHelmet(player) is { } helmet
            ? ItemModStats.ModifierStatValue(helmet, ItemsFor(player).Mods, Stat.LocalDisplayNearbyEnemiesAllResistancesPct) : 0;
        bool masterOfFire = playerStats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemiesHaveFireExposure) != 0;
        bool heraldryFire = playerStats.GetValueOrDefault(Stat.NearbyEnemiesHaveFireExposureWhileYouAreAffectedByHeraldOfAsh) != 0
            && ReservationAura(player, "HeraldOfAsh") is { AffectsSelf: true };
        bool heraldryCold = playerStats.GetValueOrDefault(Stat.NearbyEnemiesHaveColdExposureWhileYouAreAffectedByHeraldOfIce) != 0
            && ReservationAura(player, "HeraldOfIce") is { AffectsSelf: true };
        bool heraldryLightning = playerStats.GetValueOrDefault(Stat.NearbyEnemiesHaveLightningExposureWhileYouAreAffectedByHeraldOfThunder) != 0
            && ReservationAura(player, "HeraldOfThunder") is { AffectsSelf: true };
        bool greyWind = false;
        if (alive && playerStats.GetValueOrDefault(Stat.NearbyEnemiesHaveFireExposureWhileYouAreAtMaximumRage) != 0)
        {
            var rage = player.Rage.Read(now, RageStats.Inputs(player, playerStats.GetValueOrDefault));
            greyWind = rage.Maximum > 0 && rage.Current == rage.Maximum;
        }
        var nearbyExposures = (
            Fire: alive && (masterOfFire || heraldryFire || greyWind)
                ? InflictedExposure(playerStats.GetValueOrDefault, DamageType.Fire, DefaultExposure) : 0,
            Cold: alive && heraldryCold
                ? InflictedExposure(playerStats.GetValueOrDefault, DamageType.Cold, DefaultExposure) : 0,
            Lightning: alive && heraldryLightning
                ? InflictedExposure(playerStats.GetValueOrDefault, DamageType.Lightning, DefaultExposure) : 0);
        // Ramako, Sun's Light (Chieftain) & Settling Ash (tree notable): stationary-conditioned radius-0 templates.
        int? ramakoFireDotResist = null;
        bool settlingAsh = false;
        if (alive && !player.Walk.Moving(now) && currentNodes.Length > 0)
        {
            foreach (var buff in PassiveBuffAuras.SelfBuffsFor(currentNodes, hardMode, IsStatefulSelfBuff))
            {
                if (buff.Template == RamakoNormalTemplate)
                {
                    int val = StatValueFrom(buff, Stat.NearbyEnemiesFireDotResistanceIsPctWhileYouAreStationary);
                    ramakoFireDotResist = ramakoFireDotResist is int cur ? Math.Min(cur, val) : val;
                }
                else if (buff.Template == RamakoHardmodeTemplate
                    && StatValueFrom(buff, Stat.NearbyEnemiesNoFireDotResistanceWhileYouAreStationary) != 0)
                    ramakoFireDotResist = ramakoFireDotResist is int cur ? Math.Min(cur, 0) : 0;
                else if (buff.Template == SettlingAshTemplate)
                {
                    int seconds = StatValueFrom(buff, Stat.CoverNearbyEnemiesInAshIfHaventMovedInPastXSeconds);
                    if (seconds > 0 && double.IsFinite(player.StationarySince) && now - player.StationarySince >= seconds)
                        settlingAsh = true;
                }
            }
        }
        var here = player.Walk.Position(now);
        // A synthetic enemy aura carries Pride's buff. Each affected monster keeps an independent ramp per source.
        bool enemyAurasAllowed = playerStats.GetValueOrDefault(Stat.NonCurseAurasOnlyApplyToYouAndLinkedTargets) == 0;
        int enemyEffect = ActorScale.Saturate((long)player.Pools.AuraEffectPct
            - playerStats.GetValueOrDefault(Stat.AuraEffectOnSelfFromYourSkillsPlusPct)
            + playerStats.GetValueOrDefault(Stat.NonCurseAuraEffectPlusPctVsEnemies));
        var pride = enemyAurasAllowed ? player.Auras.Values.FirstOrDefault(a => AuraCatalog.Family(a.EffectId) == "Pride") : null;
        (int Min, int Max) prideValues = default;
        if (pride is not null)
        {
            var skills = SkillsFor(player);
            int prideRadius = AuraRadius.Of(pride, player.Pools.AuraAreaPct, skills, Stats);
            prideValues = AuraCatalog.PridePhysicalDamageTaken(pride, enemyEffect, skills, Stats);
            auras.Add(new PassiveBuffAuras.Aura(0, "Pride", AuraCatalog.PrideBuffRow, prideRadius, [3], []));
        }
        // Flesh and Stone's Blood Stance affects physical hits, with distance falloff (worked out when a hit reads it).
        // Sand Stance's hit reduction belongs to the incoming-hit executor, not the blind aura.
        var flesh = enemyAurasAllowed
            ? player.Auras.Values.FirstOrDefault(a => AuraCatalog.Family(a.EffectId) == "FleshAndStone") : null;
        int fleshRadius = 0, fleshPhysical = 0;
        if (flesh is not null)
        {
            var skills = SkillsFor(player);
            fleshRadius = FleshAndStoneRadius(player, flesh, playerStats.GetValueOrDefault(Stat.FleshAndStoneAreaOfEffectPlusPct));
            if (flesh.Stance != "Sand")
                fleshPhysical = AuraCatalog.FleshAndStonePhysicalTaken(flesh, enemyEffect, skills, Stats);
        }
        var impurities = AddImpurityEnemyAuras(player, now, auras);
        var curses = CurseAuras(player, out var curseStats);
        // Doryani's Prototype: its aura carries the wearer's own effective (capped) lightning resistance to the enemies
        // around him, negative included (floored at -200% and capped at his max lightning resistance).
        int? lightningEquals = alive && StatOf(playerStats, Stat.NearbyEnemiesLightningResistEqualToYours) > 0
            ? GameServer.Core.World.DamageModel.Capped(
                Resistance(player, GameServer.Core.World.DamageType.Lightning),
                MaxResistance(player, GameServer.Core.World.DamageType.Lightning))
            : null;
        var cursedCorpses = alive ? OwnCursedCorpses(player, now, StatOf(playerStats, CursedCorpseBlast)) : [];
        if (cursedCorpses.Count > 0 || steps.HadCursedCorpses)
            SyncZones(player, player.Id, ZoneKind.CursedCorpses, cursedCorpses.Select(c => (c.Id, KillExplosionRadius, c.At)),
                new(ReachesHostileMonsters(player, body: false), Changed: id => MonsterDebuffsChanged(player, id.Value)));
        steps.HadCursedCorpses = cursedCorpses.Count > 0;
        var aegis = PhysicalAegisStatus(player, now);
        int aegisReach = alive && aegis.Active && PhysicalAegisHasBlind(player, aegis) ? PhysicalAegisRadius(player, aegis) : 0;
        bool trackPresence = alive
            && (StatOf(playerStats, Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPerSecondInYourPresenceUpTo100Pct) > 0
                || StatOf(playerStats, Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPer2SecondsInYourPresenceUpTo50Pct) > 0);
        bool cursing = alive && !InTown(player);
        if (cursing)
        {
            AddHelmetEnemyAura(player, auras, 296, "NearbyEnemiesIncreasedFireColdResistUnique__1_", 1459, 30, [3]);
            AddHelmetEnemyAura(player, auras, 528, "UniqueEnemyLifeReserved", 2168, 30, [3, 4]);
            if (HasActiveGarbAura(player, GarbCriticalTemplate))
                auras.Add(new(GarbCriticalTemplate, "NearbyEnemiesCannotCritUnique__1", GarbCriticalBuff, GarbCriticalRadius, [3], []));
        }
        int totemDamageTaken = cursing ? playerStats.GetValueOrDefault(Stat.TotemsNearbyEnemiesDamageTakenPlusPct) : 0;
        int perPair = cursing ? playerStats.GetValueOrDefault(Stat.NearbyEnemiesPhysicalDamageTakenPlusPctPer2fortificationOnYou) : 0;
        int fortifyDamageTaken = perPair == 0 ? 0 : ActorScale.Saturate((long)perPair
            * (EvaluateFortificationLocked(player, now, playerStats).Value.Current / 2));
        TotemState.Totem[] surveillance = totemDamageTaken == 0 ? [] : [.. player.Totems.Living(now)];
        if (surveillance.Length > 0 || steps.HadSurveillanceTotems)
            SyncZones(player, player.Id, ZoneKind.SurveillanceTotems, surveillance.Select(t => (t.Id, 30, t.At)),
                new(ReachesHostileMonsters(player, body: false), Changed: id => MonsterDebuffsChanged(player, id.Value)));
        steps.HadSurveillanceTotems = surveillance.Length > 0;
        bool zeroChaosResistance = cursing && playerStats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemyNoChaosDamageResistance) != 0;
        bool maddening = MaddeningPresenceActive(player, now);
        // Who each aura reaches follows the walkers' moves; entering or leaving one steps that monster.
        SyncZones(player, player.Id, EnemyAuraZones, !alive ? []
            : [.. auras.Select(a => ((uint)a.Definition, a.Radius, here)),
                .. flesh is not null ? [(FleshZone, fleshRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. nearbyChill ? [(NearbyChillZone, chillRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. tyrantResistance < 0 ? [(TyrantCrownZone, UniqueHelmetAuraRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. lightningEquals is not null ? [(DoryaniZone, DoryaniAuraRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. zeroChaosResistance ? [(OriginalSinZone, OriginalSinAuraRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. ramakoFireDotResist is not null ? [(RamakoZone, RamakoRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. settlingAsh ? [(SettlingAshZone, SettlingAshRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. championTauntRadius > 0 ? [(ChampionTauntZone, championTauntRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. trackPresence ? [(PresenceZone, PresenceRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. maddening ? [(MaddeningPresenceZone, MaddeningPresenceRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. blindRadius is int blindAt and > 0 ? [(BlindZone, blindAt, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. aegisReach > 0 ? [(AegisBlindZone, aegisReach, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. nearbyExposures.Fire < 0 ? [(NearbyFireExposureZone, 30, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. nearbyExposures.Cold < 0 ? [(NearbyColdExposureZone, 30, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. nearbyExposures.Lightning < 0 ? [(NearbyLightningExposureZone, 30, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. fortifyDamageTaken != 0 ? [(FortifyTakenZone, 30, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. cursing ? curses.Select(c => (CurseZone + c.Aura.SkillId, c.Radius, here)) : Array.Empty<(uint, int, (int, int))>()],
            new(ReachesHostileMonsters(player, body: false), new EntityId(player.Id), id => MonsterDebuffsChanged(player, id.Value)));
        // Yoke of Suffering: each wearer keeps their own value on a shared monster (PerAilmentTypeTaken).
        int perAilmentType = StatOf(playerStats, Stat.AilmentTypesApplyDamageTakenPlusPct);
        var hash = new HashCode();
        hash.Add(alive); hash.Add(InTown(player)); hash.Add(player.EnemyDebuffs.TauntedDamageTakenPct); hash.Add(perAilmentType);
        hash.Add(trackPresence); hash.Add(maddening);
        foreach (var a in auras)
        {
            hash.Add(a.Definition); hash.Add(a.Radius); hash.Add(a.Template);
            foreach (var s in a.Stats) hash.Add(s);
        }
        hash.Add(nearbyChill); hash.Add(chillRadius);
        hash.Add(nearbyExposures);
        hash.Add(tyrantResistance);
        hash.Add(ramakoFireDotResist); hash.Add(settlingAsh); hash.Add(championTauntRadius);
        hash.Add(totemDamageTaken);
        hash.Add(fortifyDamageTaken);
        foreach (var totem in surveillance) hash.Add(totem.Id);
        if (nearbyChill)
        {
            hash.Add(playerStats.GetValueOrDefault(Stat.VirtualChillEffectPlusPct));
            hash.Add(playerStats.GetValueOrDefault(Stat.ElementalistChillMaximumMagnitudeOverride));
            hash.Add(playerStats.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfChill));
        }
        hash.Add(pride?.Buff); hash.Add(prideValues); hash.Add(fleshRadius); hash.Add(fleshPhysical); hash.Add(lightningEquals); hash.Add(zeroChaosResistance);
        if (impurities is not null)
            foreach (var (row, until) in impurities) { hash.Add(row); hash.Add(until); }
        // A curse aura's application reads the player's stats.
        foreach (var c in curses) { hash.Add(c.Aura.SkillId); hash.Add(c.Radius); hash.Add(c.MadnessSeconds); }
        if (curseStats is not null) hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(curseStats));
        return new(alive, auras, pride?.Buff, prideValues, fleshRadius, fleshPhysical, lightningEquals, zeroChaosResistance,
            ramakoFireDotResist, settlingAsh, championTauntRadius, perAilmentType, curses, curseStats,
            [.. cursedCorpses.Select(c => c.Id)], alive && StatOf(playerStats, Stat.EnemiesNearMarkedEnemyAreBlinded) > 0,
            impurities, nearbyChill ? playerStats : null, chillRadius, nearbyExposures,
            totemDamageTaken, surveillance, fortifyDamageTaken, trackPresence, tyrantResistance, hash.ToHashCode());
    }

    public static async Task EnemyDebuffsTick(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
        ushort[] nodes = [.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated,
            .. player.Character.DescendancyNodes, .. AllocatedClusterNotableGraphIds(player),
            .. AnointPassives.GrantedFor(player), .. ForbiddenPassives.GrantedArrayFor(player)];
        bool hardMode = LeagueFor(player).HardMode;
        // Outside the lock: the first call loads the aura table from PassiveSkills.
        var all = PassiveBuffAuras.EnemyAurasFor(nodes, hardMode, EnemyAuraActs);
        await Send(player, [], null, atGate: () =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea) return null;
            now = AreaTime(player);
            ushort[] currentNodes = [.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated,
                .. player.Character.DescendancyNodes, .. AllocatedClusterNotableGraphIds(player),
                .. AnointPassives.GrantedFor(player), .. ForbiddenPassives.GrantedArrayFor(player)];
            bool currentHardMode = LeagueFor(player).HardMode;
            var current = nodes.SequenceEqual(currentNodes) && hardMode == currentHardMode ? all
                : PassiveBuffAuras.EnemyAurasFor(currentNodes, currentHardMode, EnemyAuraActs);
            var steps = DebuffStepsOf.GetValue(player, static owner => new(owner));
            if (!CurrentGameWork) return null;
            var scope = PrepareEnemyDebuffs(player, now, current, currentNodes, currentHardMode, steps);
            uint[] ids;
            lock (steps.Gate)
            {
                bool everyone = !steps.Stepped || steps.Scope != scope.Hash;
                (steps.Scope, steps.Stepped) = (scope.Hash, true);
                ids = everyone ? [.. player.Area.Monsters.Keys,
                    .. steps.NearbyChills.Keys.Where(id => !player.Area.Monsters.ContainsKey(id))] : [.. steps.Changed];
                steps.Changed.Clear();
            }
            var bytes = new List<byte>();
            var counts = new int[2];
            foreach (uint id in ids)
            {
                if (player.Area.Monsters.TryGetValue(id, out var m))
                    StepMonsterDebuffsLocked(player, scope, steps, id, m, now, bytes, counts);
                else
                {
                    if (steps.NearbyChills.Remove(id, out var departed)) steps.RemoveNearbyChill(departed, now);
                    if (player.Area.DormantMonsters.TryGetValue(id, out var dormant)) ForgetMalignantMadnessSource(player, dormant, now);
                }
            }
            ReconcileBlinds(player, now, scope.CursedCorpses, scope.MarkBlind, counts);
            if (counts[0] + counts[1] > 0)
                Console.WriteLine($"[gateway] {player.Connection.Remote} enemy debuffs: {counts[0]} added, {counts[1]} removed (t={now:0.000})");
            return bytes.Count == 0 ? null : [.. bytes];
        });
    }

    // One monster's share of the player's debuffs (see DebuffSteps), and its next wake.
    static void StepMonsterDebuffsLocked(Player player, EnemyDebuffScope scope, DebuffSteps steps, uint id, SpawnedMonster m, double now,
        List<byte> bytes, int[] counts)
    {
        bool In(uint key) => InZone(player, player.Id, EnemyAuraZones, key, id);
        StepCursesLocked(player, scope.Curses, scope.CurseStats, id, m, now, skill => In(CurseZone + skill));
        // Rupture outlives short bleeds and the attacker; only its own timers or the target's death end it.
        SettleBleeding(m, now);
        if (MonsterShown(player, id))
            foreach (var packet in PresentRupturesLocked(player, id, m, now)) bytes.AddRange(packet);
        bool living = scope.Alive && !m.Dead && m.Life > 0 && m.Hostile;
        if (steps.NearbyChills.Count != 0 || scope.ChillStats is not null)
        {
            bool covered = living && scope.ChillStats is not null && In(NearbyChillZone);
            if (steps.NearbyChills.TryGetValue(id, out var previous) && (!covered || !ReferenceEquals(m, previous)))
            {
                steps.RemoveNearbyChill(previous, now);
                steps.NearbyChills.Remove(id);
            }
            if (covered && scope.ChillStats is { } chill)
            {
                bool alreadyChilled = steps.NearbyChills.ContainsKey(id);
                bool applied = m.Ailments.KeepPermanentAura(MonsterElementalAilments.Kind.Chill, steps.ChillSource,
                    now, chill.GetValueOrDefault, name => m.Effects[name]);
                if (applied)
                {
                    steps.NearbyChills[id] = m;
                    if (!alreadyChilled) player.RecentEvents.Record(StatConditions.ChilledEnemy, now);
                }
                else steps.NearbyChills.Remove(id);
                RecordGlacialCageAuraChill(m, player.Id, steps.ChillSource, now, applied ? double.PositiveInfinity : now,
                    chill.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfChill));
            }
        }
        for (int i = 0; i < ExposureTypes.Length; i++)
        {
            int val = i switch
            {
                0 => scope.NearbyExposures.Fire,
                1 => scope.NearbyExposures.Cold,
                _ => scope.NearbyExposures.Lightning,
            };
            if (SetNearbyExposure(m, i, player.Id, living && val < 0 && In(NearbyExposureZones[i]) ? val : 0, out bool newlyApplied)
                && newlyApplied)
                player.RecentEvents.Record("inflicted_exposure", now);
        }
        SetNearbyAsh(m, player.Id, living && scope.SettlingAsh && In(SettlingAshZone));
        if (living && scope.ChampionTauntRadius > 0 && In(ChampionTauntZone)
            && (m.TauntingPlayerId != player.Id || m.TauntedUntil <= now))
            ApplyPlayerTauntLocked(player, m, now, 3);
        // One timed debuff: its buff shown for the time left, shown again when that changes, taken off when it ends or
        // the monster or the player dies. Whether it is on.
        bool Timed(ref double until, ref double shown, ref ushort buff, ushort row, IReadOnlyList<uint>? values, double rate = 1)
        {
            bool on = living && until > now;
            if (!on) until = double.NegativeInfinity;
            if (buff != 0 && (!on || shown != until))
            {
                player.Area.Buffs.Clear(id, row, player.Id);
                buff = 0;
                counts[1]++;
            }
            if (on && buff == 0)
            {
                shown = until;
                buff = 1;
                player.Area.Buffs.Set(id, new(row, player.Id, Values: values,
                    U68: double.IsFinite(until) ? Buff.Seconds((until - now) * rate) : null));
                counts[0]++;
            }
            return on;
        }
        int tauntedTaken = StepPlayerTauntLocked(player, id, m, now, counts);
        PresentTimedIntimidateLocked(player.Area, id, m, now, counts);
        Timed(ref m.UnnervedUntil, ref m.UnnerveShownUntil, ref m.UnnerveBuff, UnnervedBuffRow, null);
        Timed(ref m.CrushedUntil, ref m.CrushShownUntil, ref m.CrushBuff, CrushedBuffRow, null);
        Timed(ref m.MaimedUntil, ref m.MaimShownUntil, ref m.MaimBuff, MaimedBuffRow, null);
        double hinderUntil = Math.Max(Math.Max(m.HinderedUntil, m.TotemHinderedUntil), BlightHinder(m, now).Until);
        hinderUntil = Math.Max(hinderUntil, CurseHinder(m, now).Until);
        if (m.WitherHinders is { } variableHinders)
        {
            variableHinders.RemoveAll(h => !living || h.Until <= now);
            if (variableHinders.Count == 0) m.WitherHinders = null;
            else hinderUntil = Math.Max(hinderUntil, variableHinders.Max(h => h.Until));
        }
        if (!Timed(ref hinderUntil, ref m.HinderShownUntil, ref m.HinderBuff, HinderedBuffRow, null))
            m.HinderedUntil = m.TotemHinderedUntil = double.NegativeInfinity;
        PresentCoveredInAshLocked(player.Area, id, m, now, counts);
        Timed(ref m.CoveredInFrostUntil, ref m.CoveredInFrostShownUntil, ref m.CoveredInFrostBuff,
            CoveredInFrostBuffRow, CoveredInFrostBuffValues);
        StepDebilitateLocked(player, id, m, now);
        for (int i = 0; i < ExposureTypes.Length; i++)
            PresentElementExposureLocked(player.Area, id, m, i, now, counts);
        // Its Withered stacks: one buff with their count and the time the last one has left, shown
        // again when either changes; off when none runs or the monster dies.
        bool witherTarget = !m.Dead && m.Life > 0 && m.Hostile;
        if (m.Withered.Count > 0)
        {
            if (witherTarget) PruneTimedWitherLocked(m, now);
            else
            {
                m.Withered.Clear();
                TimedWitherResistances.Remove(m);
            }
        }
        var (stacks, witheredPct, witheredUntil, _, _) = witherTarget ? ReadWithered(m, now) : default;
        uint witheredTotal = (uint)Math.Clamp(Math.Round(witheredPct), 0, uint.MaxValue);
        if (stacks > 0 || m.WitherBuff != 0)
        {
            if (m.WitherBuff != 0 && (stacks != m.WitherShownStacks || witheredUntil != m.WitherShownUntil
                    || witheredTotal != m.WitherShownTotal))
            {
                player.Area.Buffs.Clear(id, WitheredBuffRow, id);
                m.WitherBuff = 0;
                counts[1]++;
            }
            if (stacks > 0 && m.WitherBuff == 0)
            {
                (m.WitherShownStacks, m.WitherShownUntil, m.WitherShownTotal) = (stacks, witheredUntil, witheredTotal);
                m.WitherBuff = 1;
                player.Area.Buffs.Set(id, new(WitheredBuffRow, id, Values: [witheredTotal, 1],
                    U68: Buff.Seconds(witheredUntil - now), Stacks: (ushort)stacks, U82: 0));
                counts[0]++;
            }
        }
        // Impaled (BuffDefinitions row 1217, IsRecovery=0): keep m.Impale intact on corpses for Call of Steel.
        bool impaleTarget = !m.Dead && m.Life > 0 && m.Hostile;
        var (impaleStacks, impaleUntil, impaleEarliest) = impaleTarget ? m.Impale.ActivePresentation(now) : default;
        if (impaleStacks > 0 || m.ImpaleBuff != 0)
        {
            if (m.ImpaleBuff != 0 && (impaleStacks != m.ImpaleShownStacks || impaleUntil != m.ImpaleShownUntil))
            {
                player.Area.Buffs.Clear(id, ImpaledBuffRow, id);
                m.ImpaleBuff = 0;
                counts[1]++;
            }
            if (impaleStacks > 0 && m.ImpaleBuff == 0)
            {
                (m.ImpaleShownStacks, m.ImpaleShownUntil) = (impaleStacks, impaleUntil);
                m.ImpaleBuff = 1;
                player.Area.Buffs.Set(id, new(ImpaledBuffRow, id,
                    U68: Buff.Seconds(impaleUntil - now),
                    Stacks: (ushort)Math.Min(ushort.MaxValue, impaleStacks), U82: 0));
                counts[0]++;
            }
        }
        if (m.PlayerAuras.Count > 0)
            foreach (var ((peer, definition), _) in m.PlayerAuras.ToArray())
                if (peer == player.Id && (!living || scope.Auras.All(a => a.Definition != definition) || !In(definition)))
                {
                    player.Area.Buffs.Clear(id, definition, peer);
                    m.PlayerAuras.Remove((peer, definition));
                    counts[1]++;
                }
        int elemental = 0;
        uint elementalKey = Stat.ElementalDamageTakenPlusPct;
        Dictionary<uint, int>? passiveStats = null;
        foreach (var aura in scope.Auras)
        {
            if (!living || !In(aura.Definition)) continue;
            if (!m.PlayerAuras.ContainsKey((player.Id, aura.Definition)))
            {
                m.PlayerAuras[(player.Id, aura.Definition)] = 1;
                player.Area.Buffs.Set(id, new(aura.Definition, player.Id,
                    Values: aura.Row == GarbCriticalTemplate ? [1u] : null));
                counts[0]++;
            }
            if (scope.Impurities?.TryGetValue(aura.Definition, out double until) == true)
                m.MarkSource(player.Id, ImpurityMark(aura.Definition)!, until);
            foreach (var (sKey, sVal) in aura.Stats)
            {
                if (sKey == elementalKey)
                {
                    elemental += sVal;
                    continue;
                }
                if (sKey == Stat.BasePhysicalDamagePctToConvertToFire || sKey == Stat.BaseFromEnemyPhysicalDamagePctToConvertToFire
                    || sVal == 0)
                    continue;
                passiveStats ??= new Dictionary<uint, int>();
                if (!passiveStats.TryGetValue(sKey, out int cur)) passiveStats[sKey] = sVal;
                else if (sVal < 0 || cur < 0) passiveStats[sKey] = Math.Min(cur, sVal);
                else passiveStats[sKey] = Math.Max(cur, sVal);
            }
            if (aura.Template == TricksterActionSpeedCapTemplate)
            {
                passiveStats ??= new Dictionary<uint, int>();
                passiveStats[Stat.ActionSpeedIsAtMost90Pct] = 1;
            }
        }
        SetPassiveEnemyAuraStats(m, player.Id, passiveStats);
        ushort? prideBuff = living && scope.PrideBuff.HasValue && In(AuraCatalog.PrideBuffRow) ? scope.PrideBuff : null;
        int flesh = living && scope.FleshPhysical > 0 && In(FleshZone) ? scope.FleshPhysical : 0;
        StepPhysicalEnemyAuras(m, player, now, prideBuff, scope.PrideValues, flesh, scope.FleshRadius);
        double wake = StepMalignantMadnessLocked(player, m, scope.Curses, now, living, living && In(MaddeningPresenceZone));
        // Doryani's Prototype: the monsters in its zone keep his lightning resistance until they leave it, he dies or
        // takes the chest off (a hash change re-steps everyone). Offset keeps 0% distinct from SetSourceValue's removal.
        m.SetSourceValue(player.Id, LightningResistEqualsYours,
            living && scope.LightningEquals is int ownResist && In(DoryaniZone) ? ownResist + DoryaniResistOffset : 0);
        m.SetSourceValue(player.Id, TyrantCrownResistance, living && In(TyrantCrownZone) ? scope.TyrantResistance : 0);
        m.SetSourceValue(player.Id, OriginalSinZeroChaosResistance, living && scope.ZeroChaosResistance && In(OriginalSinZone) ? 1 : 0);
        // Ramako, Sun's Light: while stationary, nearby enemies' Fire Resistance against DoT is -20% (0% Hardmode).
        m.SetSourceValue(player.Id, RamakoFireDotResistKey,
            living && scope.RamakoFireDotResist is int ramako && In(RamakoZone) ? ramako + RamakoResistOffset : 0);
        // Bottled Faith & passive enemy auras: track per-source so another player stepping the monster never wipes them.
        int consecrated = living ? ConsecratedEnemyDamageTaken(player, id) : 0;
        if (!living)
        {
            PlayerTakenDebuffsOf.Remove(m);
            m.TakenFromPlayer = (0, 0, m.TakenFromPlayer.Physical);
        }
        else
        {
            SetPlayerTakenDebuffs(m, player.Id, elemental, consecrated, out int maxElemental, out int maxConsecrated);
            m.TakenFromPlayer = (tauntedTaken + maxConsecrated, maxElemental, m.TakenFromPlayer.Physical);
        }
        m.StepPresence(player.Id, now, scope.TrackPresence && living
            && m.Rarity is (MonsterRarity.Rare or MonsterRarity.Unique) && In(PresenceZone));
        KeepPerAilmentTypeTakenLocked(player, m, living ? scope.PerAilmentType : 0);
        // Ground coverage belongs to the area. An unrelated player refreshing their own debuffs cannot remove it.
        if (!living && m is { Hostile: true, Dead: false, Life: > 0 })
            consecrated = ConsecratedEnemyDamageTaken(player, id);
        m.TakenFromPlayer.All = ActorScale.Saturate((long)tauntedTaken + consecrated);

        int nearbyTotems = 0;
        if (living)
            foreach (var totem in scope.SurveillanceTotems)
                if (totem.Alive(now) && InZone(player, player.Id, ZoneKind.SurveillanceTotems, totem.Id, id)) nearbyTotems++;
        m.SetSourceValue(player.Id, SurveillanceDamageTaken, ActorScale.Saturate((long)nearbyTotems * scope.TotemDamageTaken));
        m.SetSourceValue(player.Id, FortifyPhysicalTaken, living && scope.FortifyDamageTaken != 0 && In(FortifyTakenZone)
            ? scope.FortifyDamageTaken : 0);
        // Its next timed change: a debuff or curse ending.
        void Next(double until) { if (until > now && until < wake) wake = until; }
        Next(m.TauntedUntil); Next(m.IntimidatedUntil); Next(m.UnnervedUntil); Next(m.CrushedUntil);
        Next(m.MaimedUntil); Next(m.HinderedUntil); Next(m.TotemHinderedUntil);
        Next(BlightHinder(m, now).Until);
        if (m.WitherHinders is { } hinders)
            foreach (var hinder in hinders) Next(hinder.Until);
        Next(m.CoveredInAshUntil); Next(m.DebilitatedUntil);
        Next(m.CoveredInFrostUntil);
        foreach (double until in m.ExposureUntil) Next(until);
        foreach (var stack in m.Withered) Next(stack.Until);
        if (impaleStacks > 0) Next(impaleEarliest);
        foreach (var curse in m.Curses.Applications)
        {
            Next(curse.Until);
            Next(curse.AmplifiesAt);
            if (curse.Delayed is { } delayed) Next(delayed.StartsAt);
            Next(curse.MaledictionAt);
        }
        if (scope.Impurities is not null)
            foreach (var (row, until) in scope.Impurities)
                if (In(row)) Next(until);
        if (!double.IsFinite(wake)) return;
        lock (steps.Gate)
        {
            if (steps.Wakes.TryGetValue(id, out double asked) && asked > now && asked <= wake) return;
            steps.Wakes[id] = wake;
        }
        AfterSeconds(player, wake - now + 1e-6, () =>
        {
            lock (steps.Gate) if (steps.Wakes.GetValueOrDefault(id) == wake) steps.Wakes.Remove(id);
            MonsterDebuffsChanged(player, id);
        });
    }

    static void PresentTimedIntimidateLocked(GameArea area, uint id, SpawnedMonster m, double now, int[] counts)
    {
        if (m.Dead || m.Life == 0 || !m.Hostile || m.IntimidatedUntil <= now)
        {
            m.IntimidatedUntil = double.NegativeInfinity;
            if (m.IntimidateBuff == 0) return;
            area.Buffs.Clear(id, IntimidatedBuffRow, id);
            m.IntimidateBuff = 0;
            counts[1]++;
            return;
        }
        if (m.IntimidateBuff != 0 && m.IntimidateShownUntil == m.IntimidatedUntil) return;
        area.Buffs.Set(id, new(IntimidatedBuffRow, id,
            U68: double.IsFinite(m.IntimidatedUntil) ? Buff.Seconds(m.IntimidatedUntil - now) : null));
        m.IntimidateShownUntil = m.IntimidatedUntil;
        m.IntimidateBuff = 1;
        counts[0]++;
    }

    readonly record struct PhysicalEnemyAura(ushort? PrideBuff, double EnteredPride, (int Min, int Max) Pride,
        int Flesh, int FleshRadius);

    static readonly RuleTable<SpawnedMonster, Dictionary<Player, PhysicalEnemyAura>> PhysicalEnemyAuras = new();

    static void StepPhysicalEnemyAuras(SpawnedMonster monster, Player source, double now,
        ushort? prideBuff, (int Min, int Max) pride, int flesh, int fleshRadius)
    {
        // An active area can still hold a scalar snapshot from the pre-reload rules.
        if (!double.IsNaN(monster.PrideSince))
        {
            monster.PrideSince = double.NaN;
            monster.PridePhysicalMore = 0;
        }
        if (monster.FleshFrom is not null)
        {
            monster.FleshFrom = null;
            monster.FleshRadius = 0;
            monster.TakenFromPlayer.Physical = 0;
        }
        if (!prideBuff.HasValue && flesh == 0)
        {
            RemovePhysicalEnemyAuras(monster, source);
            return;
        }
        var sources = PhysicalEnemyAuras.GetOrCreateValue(monster);
        double entered = sources.TryGetValue(source, out var previous) && previous.PrideBuff == prideBuff
            ? previous.EnteredPride : now;
        sources[source] = new(prideBuff, entered, pride, flesh, fleshRadius);
    }

    static void RemovePhysicalEnemyAuras(SpawnedMonster monster, Player source)
    {
        if (PhysicalEnemyAuras.TryGetValue(monster, out var sources) && sources.Remove(source) && sources.Count == 0)
            PhysicalEnemyAuras.Remove(monster);
    }

    static (double Pride, int Flesh) PhysicalEnemyAuraTaken(SpawnedMonster monster, double now, bool hit)
    {
        // Keep fixed scalar modifiers that a caller set independently of a player aura.
        double pride = double.IsNaN(monster.PrideSince) ? monster.PridePhysicalMore : 0;
        int flesh = hit && monster.FleshFrom is null ? monster.TakenFromPlayer.Physical : 0;
        if (!PhysicalEnemyAuras.TryGetValue(monster, out var sources)) return (pride, flesh);

        foreach (var (source, aura) in sources)
        {
            if (source.PlayerLife == 0 || source.Closed || source.LeavingArea) continue;
            double at = double.IsNaN(now) ? AreaTime(source) : now;
            if (aura.PrideBuff.HasValue)
                pride = Math.Max(pride, AuraCatalog.PridePhysicalMore(aura.Pride.Min, aura.Pride.Max, at - aura.EnteredPride));
            // Blood Stance applies to hits only. Compare the actual values after each source's distance falloff.
            if (hit && aura.Flesh > flesh)
            {
                double distance = Dist(monster.Walk.Position(at), source.Walk.Position(at));
                int taken = (int)Math.Round(aura.Flesh * AuraCatalog.DistanceEffect(distance, aura.FleshRadius),
                    MidpointRounding.AwayFromZero);
                flesh = Math.Max(flesh, taken);
            }
        }
        return (pride, flesh);
    }

    // The blind auras: the hostile monsters in their zones that can be blinded.
    static void ReconcileBlinds(Player player, double now, IReadOnlyList<uint> cursedCorpses, bool markBlind, int[] counts)
    {
        bool alive = player.PlayerLife > 0;
        HashSet<uint> Inside(uint zone) => !alive ? [] : ZoneMembers(player, player.Id, EnemyAuraZones, zone).Select(e => e.Value)
            .Where(id => player.Area.Monsters.GetValueOrDefault(id) is { } m && m.Effects[Stat.CannotBeBlinded] == 0).ToHashSet();
        var blindedByAura = Inside(BlindZone);
        foreach (uint corpse in cursedCorpses)
            foreach (var target in ZoneMembers(player, player.Id, ZoneKind.CursedCorpses, corpse))
                if (player.Area.Monsters.GetValueOrDefault(target.Value) is { } enemy && enemy.Effects[Stat.CannotBeBlinded] == 0)
                    blindedByAura.Add(target.Value);
        if (markBlind && ActiveMarkTarget(player, now) is { } marked)
        {
            // The native mastery exposes the predicate only. Use the existing nearby blind reach for its moving centre.
            const int radius = 35;
            var centre = marked.Walk.Position(now);
            foreach (var (id, enemy) in player.Area.MonstersNear(centre, radius))
                if (id != marked.ObjectId && enemy is { Hostile: true, Dead: false, Life: > 0, OwnerId: null }
                    && enemy.Effects[Stat.CannotBeBlinded] == 0 && Dist(centre, enemy.Walk.Position(now)) <= radius)
                    blindedByAura.Add(id);
        }
        foreach (var (id, _, blinded) in player.BlindAura.Reconcile(blindedByAura, player.Area.Monsters.ContainsKey, () => 1))
        {
            if (blinded) player.Area.Buffs.Set(id, new(FlaskGrounds.BlindedBuffRow, player.Id, Tag: (ushort)BuffTag.BlindAura));
            else player.Area.Buffs.Clear(id, FlaskGrounds.BlindedBuffRow, player.Id, tag: (ushort)BuffTag.BlindAura);
            counts[blinded ? 0 : 1]++;
        }
        // Physical Aegis blinds nearby enemies only while any capacity remains. It has its own instances, so depleting the
        // Aegis removes only this source and leaves a timed hit Blind untouched.
        var aegis = PhysicalAegisStatus(player, now);
        foreach (var (id, _, blinded) in aegis.Blind.Reconcile(Inside(AegisBlindZone), player.Area.Monsters.ContainsKey, () => 1))
        {
            if (blinded) player.Area.Buffs.Set(id, new(FlaskGrounds.BlindedBuffRow, player.Id, Tag: (ushort)BuffTag.AegisBlind));
            else player.Area.Buffs.Clear(id, FlaskGrounds.BlindedBuffRow, player.Id, tag: (ushort)BuffTag.AegisBlind);
            counts[blinded ? 0 : 1]++;
        }
    }
}

using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    static readonly string[] MineAuraInputs = ["per_mine", "active_mines"];

    // The taunted buff (BuffDefinitions 408) is IsRecovery (+0x7c), so 0x1c1 carries one u32 per GrantedStats entry
    // (taunt_target_id, is_taunted; reader 0x141fe6090): the taunter and 1.
    static IReadOnlyList<uint> TauntedBuffValues(uint taunter) => [taunter, 1];

    /// <summary><c>impaled_debuff</c> (<c>BuffDefinitions</c> row 1217).</summary>
    public const ushort ImpaledBuffRow = 1217;

    static readonly string[] s_tauntDurationSecondsInputs = ["base_seconds", "increased"];

    /// <summary>How long the player's taunts last: 3 s (wiki Taunt; the Basalt Flask's reminder text), raised by
    /// taunt_duration_+%.</summary>
    public static double TauntSeconds(Func<uint, int> get)
    {
        int increased = get(Stat.TauntDurationPlusPct);
        double code = FlaskGrounds.TauntSeconds * Math.Max(0, 1 + increased / 100.0);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("taunt_duration_seconds", code, s_tauntDurationSecondsInputs, [FlaskGrounds.TauntSeconds, increased]);
    }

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
        var stats = PlayerStatValues(player);
        foreach (var m in player.Area.Monsters.Values)
        {
            if (Dist(m.Walk.Position(now), at) > radius || !ApplyPlayerTauntLocked(player, m, now, seconds, fromWarcry, stats)) continue;
            taunted++;
            if (fromWarcry) MarkWarcryTaunted(m, player.Id, m.TauntedUntil);
            if (intimidate) ApplyPlayerIntimidateLocked(player, m, now, m.TauntedUntil, stunDurationPct);
        }
        return taunted;
    }

    static bool ApplyPlayerTauntLocked(Player player, SpawnedMonster target, double now, double seconds,
        bool fromWarcry = false, IReadOnlyDictionary<uint, int>? tauntStats = null)
    {
        if (player.PlayerLife == 0 || seconds <= 0 || target.Dead || target.Life == 0 || !target.Hostile
            || !target.CanFight(player) || target.Effects[Stat.CannotBeTaunted] != 0) return false;
        if (target.TauntingPlayerId is uint previous && previous != player.Id)
        {
            if (target.TauntedUntil > now && TauntingPlayer(player, previous) is not null) return false;
            ClearPlayerTauntLocked(player.Area, target.ObjectId, target, previous);
        }
        ClearWarcryTaunted(target);
        target.TauntedUntil = now + seconds / target.RecipientDebuffRate;
        target.TauntingPlayerId = player.Id;
        target.TakenFromPlayer = target.TakenFromPlayer with
        {
            All = ActorScale.Saturate((long)TauntedDamageTaken(player, target, now, fromWarcry, tauntStats)
                + ConsecratedEnemyDamageTaken(player, target.ObjectId))
        };
        target.PresentationChanged?.Invoke();
        player.RecentEvents.Record(StatConditions.TauntedEnemy, now);
        var stats = StatSourceValues(player);
        int life = stats.GetValueOrDefault(Stat.LifeGainedOnTauntingEnemy);
        if (life > 0 && !LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault))
        {
            var leech = LeechOf(player);
            uint before = player.PlayerLife;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, life, ref leech.LifeInstantCarry, minimum: 1);
            if (player.PlayerLife != before)
            {
                leech.InstantLifeChanged = true;
                if (player.PlayerLife >= LifeCap(player)) TrimLeechLocked(player);
            }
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
        return TauntedDamageTaken(taunter, target, now);
    }

    static int TauntedDamageTaken(Player taunter, SpawnedMonster target, double now, bool fromWarcry = false,
        IReadOnlyDictionary<uint, int>? stats = null) => ActorScale.Saturate(
        (long)taunter.EnemyDebuffs.TauntedDamageTakenPct + (fromWarcry || WasWarcryTaunted(target, taunter.Id, now)
            ? (stats ?? PlayerStatValues(taunter)).GetValueOrDefault(Stat.TauntedEnemiesByWarcryDamageTakenPlusPct) : 0));

    /// <summary>This player's Yoke of Suffering value on a monster, as their enemy-debuff step sets it (0 while they do
    /// not wear it, are dead or the monster is not a living enemy): only their own entry changes.</summary>
    public static void KeepPerAilmentTypeTakenLocked(Player player, SpawnedMonster m, int value) =>
        m.SetSourceValue(player.Id, PerAilmentTypeTaken, value, AreaTime(player));

    /// <summary>A leaving player's per-source values come off the instance's monsters (SpawnedMonster.ForgetSource);
    /// the other participants' stay.</summary>
    public static void ForgetSourceValues(Player player)
    {
        if (DebuffStepsOf.TryGetValue(player, out var steps)) steps.ClearNearbyChills();
        MaddeningPresenceOf.Remove(player);
        KeepChillingAreaLightning(player, 0);
        ForgetAscendancyBuffs(player);
        ForgetDrowningDomain(player);
        if (player.FlaskGrounds.Any) WakeAlliesForGrounds(player);
        double now = AreaTime(player);
        foreach (var m in player.Area.Monsters.Values) Forget(m);
        foreach (var m in player.Area.DormantRoster.Values) Forget(m);

        void Forget(SpawnedMonster m)
        {
            bool hadLifeReserved = m.HasSourceValues && m.HasSourceValue(player.Id, NearbyLifeReservationSourceKey);
            bool hadProfaneMalediction = m.HasSourceValues && (m.HasSourceValue(player.Id, ProfaneMaledictionSourceKey)
                || m.HasSourceValue(player.Id, NearbyMaledictionSourceKey));
            bool hadBlindMalediction = RemoveBlindMaledictionOwner(m, player);
            m.ForgetSource(player.Id, now);
            // Leaving drops the owner's zones before their next aura step, including on dormant monsters.
            if (m.PlayerAuras.Count != 0)
                foreach (var key in m.PlayerAuras.Keys.Where(key => key.Peer == player.Id).ToArray())
                {
                    m.PlayerAuras.Remove(key);
                    player.Area.Buffs.Clear(m.ObjectId, key.Definition, player.Id);
                }
            if (hadLifeReserved) SyncNearbyLifeReservation(player, m.ObjectId, m);
            if (hadProfaneMalediction || hadBlindMalediction) PresentMaledictionLocked(player, m.ObjectId, m, now);
            RemovePlayerCursesOnMonsterLocked(player, m.ObjectId, m, allOwned: true);
            RemovePhysicalEnemyAuras(m, player);
            ForgetMalignantMadnessSource(player, m, now);
            Mania.ForgetSource(player, m, now);
            Barnacles.ForgetSource(player, m, now);
            ForgetBrineRot(player, m);
            RemovePassiveEnemyAuraStats(m, player.Id);
            if (SetPlayerTakenDebuffs(m, player.Id, 0, 0, out int maxElem, out int maxCons))
            {
                int tauntAll = m.TauntingPlayerId is uint taunterId && m.TauntedUntil > now
                    && TauntingPlayer(player, taunterId) is { } taunter ? taunter.EnemyDebuffs.TauntedDamageTakenPct : 0;
                m.TakenFromPlayer = (tauntAll + maxCons, maxElem, m.TakenFromPlayer.Physical);
            }
            if (SetNearbyAsh(m, player.Id, false, now)) PresentCoveredInAshLocked(player.Area, m.ObjectId, m, now);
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
        public int Scope, AreaWideScope;
        public bool Stepped, HadCursedCorpses, HadSurveillanceTotems, HadSabotageMines;
        public sealed record CachedAuraSnapshot(
            ushort[] Nodes, IReadOnlyList<PassiveBuffAuras.Aura> Auras,
            bool HardMode, PlayerInventories Items,
            long ItemChanges, long ItemMutations, long GemContent, long GrantedPassivesRev,
            int TattooRevision, int GameDataRevision, long ModsRevision, long ExtraModsRevision,
            long SourceRevision,
            HashSet<uint>? Inactive, int ClassRow, AscendancyIdentity? MainAscSelection,
            int PassivesCount, int AscCount, int DescCount, int ClusterCount,
            ulong Hash1, ulong Hash2);

        public readonly HashSet<uint> Changed = [];
        public readonly HashSet<uint> Touched = [];
        public readonly Dictionary<uint, SpawnedMonster> NearbyChills = [];
        public readonly Dictionary<uint, SpawnedMonster> NearbyFlaskShocks = [];
        public CachedAuraSnapshot? CachedAura;
        // Nearby chill writes to monsters that survive reload. The previous generation can clear its own aura even
        // after the replacement has applied a new one for the same player.
        public readonly ulong ChillSource = 1UL << 63
            | (((ulong)(CombatLifetime?.Generation ?? 0) & 0x3fff_ffffUL) << 32) | player.Id;
        public readonly ulong FlaskShockSource = (3UL << 62)
            | (((ulong)(CombatLifetime?.Generation ?? 0) & 0x3fff_ffffUL) << 32) | player.Id;
        // Each monster's next timed change on the area's timers (the earliest one asked for).
        public readonly Dictionary<uint, double> Wakes = [];

        public void RemoveNearbyChill(SpawnedMonster target, double now)
        {
            target.Ailments.RemoveAura(MonsterElementalAilments.Kind.Chill, ChillSource);
            EndGlacialCageAuraChill(target, player.Id, ChillSource, now);
        }

        public void RemoveNearbyFlaskShock(SpawnedMonster target, double now) =>
            target.Ailments.RemoveAura(MonsterElementalAilments.Kind.Shock, FlaskShockSource, now);

        public void ClearNearbyChills()
        {
            double now = AreaTime(player);
            foreach (var target in NearbyChills.Values) RemoveNearbyChill(target, now);
            NearbyChills.Clear();
            foreach (var target in NearbyFlaskShocks.Values) RemoveNearbyFlaskShock(target, now);
            NearbyFlaskShocks.Clear();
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
        FortifyTakenZone = 0x1000B, OriginalSinZone = 0x1000C, PresenceZone = 0x1000D, MaddeningPresenceZone = 0x10012,
        MaledictionZone = 0x10013, LifeReservationZone = 0x10014, SolarisExposureZone = 0x10015;
    // Bog Shaman's Vile Imprecations (BuffTemplates 676 CustomAscendancyMalediction, AuraRadius 60).
    const int MaledictionAuraRadius = 60;
    // Puppeteer's Enervating Presence (BuffTemplates 673 CustomAscendancyNearbyEnemyLifeReserved, AuraRadius 60,
    // BuffDefinitions 2168 unique_life_reservation_aura).
    const int LifeReservationAuraRadius = 60;
    const ushort LifeReservationBuffRow = 2168;
    const string NearbyLifeReservationSourceKey = "nearby_enemy_life_reserved";
    static readonly uint[] NearbyExposureZones = [NearbyFireExposureZone, NearbyColdExposureZone, NearbyLightningExposureZone];
    const int OriginalSinAuraTemplate = 280, OriginalSinAuraRadius = 60;
    const uint TyrantCrownZone = 0x1000E, NearbyFlaskShockZone = 0x1000F, FlaskDespairZone = 0x10010, FlaskVulnerabilityZone = 0x10011;
    const string TyrantCrownResistance = "tyrant_crown_resistance";
    const string OriginalSinZeroChaosResistance = "original_sin_zero_chaos_resistance";
    const string NearbyMaledictionSourceKey = "nearby_enemies_have_malediction";
    const string FortifyPhysicalTaken = "nearby_enemies_physical_damage_taken_+%_per_2fortification_on_you";
    const string SurveillanceDamageTaken = "near_live_totem_damage_taken";
    // Mine Mastery: "near" a mine is the usual 60 cells (Slayer.NearbyRadius); the effect adds up to 10%.
    public const string SabotageMineDamageTaken = "near_armed_mine_damage_taken";
    const int SabotageMineRadius = 60, SabotageMineCap = 10;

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
        return index >= 0 && AnyNearbyExposures && NearbyExposuresOf.TryGetValue(target, out var exposure) ? exposure.Strongest[index] : 0;
    }

    static volatile bool AnyNearbyExposures;

    static bool SetNearbyExposure(SpawnedMonster target, int index, uint source, int value, out bool newlyApplied)
    {
        newlyApplied = false;
        if (!NearbyExposuresOf.TryGetValue(target, out var exposure))
        {
            if (value == 0) return false;
            AnyNearbyExposures = true;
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
        AnyNearbyAsh && NearbyAshSourcesOf.TryGetValue(target, out var sources) && sources.Count > 0;

    static volatile bool AnyNearbyAsh;

    static bool SetNearbyAsh(SpawnedMonster target, uint source, bool active, double now)
    {
        if (!NearbyAshSourcesOf.TryGetValue(target, out var sources))
        {
            if (!active) return false;
            AnyNearbyAsh = true;
            sources = NearbyAshSourcesOf.GetOrCreateValue(target);
        }
        bool changed = active ? sources.Add(source) : sources.Remove(source);
        if (changed && sources.Count == (active ? 1 : 0))
        {
            var ash = AshTaken.GetOrCreateValue(target);
            ash.ForgetEnded(now - 10);
            if (active) ash.Add(now, double.PositiveInfinity, CoveredInAshFireTakenPct, source: 1);
            else ash.EndSource(1, now);
        }
        if (sources.Count == 0) NearbyAshSourcesOf.Remove(target);
        return changed;
    }

    static void PresentCoveredInAshLocked(GameArea area, uint id, SpawnedMonster target, double now, int[]? counts = null)
    {
        bool living = !target.Dead && target.Life > 0 && target.Hostile;
        if (!living)
        {
            NearbyAshSourcesOf.Remove(target);
            AshTaken.Remove(target);
            target.CoveredInAshUntil = double.NegativeInfinity;
        }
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
    // Augury of Penitence -8% elemental dmg dealt, One Step Ahead 90% enemy action speed cap). ElementalDamageTakenPlusPct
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

    const int HelmetElementalTakenTemplate = 252;
    // These native item BuffTemplates apply to hostile targets within 60 cells of the wearer.
    static readonly (uint Display, uint Applied, int Template, ushort Buff, string Name)[] HelmetEnemyAuras =
    [
        (Stat.LocalDisplayNearbyEnemyPhysicalDamageTakenPlusPct, Stat.PhysicalDamageTakenPlusPct, 251, 1192, "EnemyPhysicalDamageTakenAuraUber1_"),
        (Stat.LocalDisplayNearbyEnemyElementalDamageTakenPlusPct, Stat.ElementalDamageTakenPlusPct, HelmetElementalTakenTemplate, 1529, "EnemyElementalDamageTakenAuraUber1"),
        (Stat.LocalDisplayNearbyEnemyLightningDamageResistancePct, Stat.BaseLightningDamageResistancePct, 297, 1190, "EnemyLightningResistanceAuraInfluence1_"),
        (Stat.LocalDisplayNearbyEnemyFireDamageResistancePct, Stat.BaseFireDamageResistancePct, 298, 1188, "EnemyFireResistanceAuraInfluence1"),
        (Stat.LocalDisplayNearbyEnemyColdDamageResistancePct, Stat.BaseColdDamageResistancePct, 299, 1189, "EnemyColdResistanceAuraInfluence1__"),
        (Stat.LocalDisplayNearbyEnemyChaosDamageResistancePct, Stat.BaseChaosDamageResistancePct, 300, 1191, "EnemyChaosResistanceAuraInfluence1_"),
    ];

    // Garb of the Ephemeral grants an enemy aura, independent of the action speed floor on allies.
    const ushort GarbCriticalBuff = 1290;
    const int GarbCriticalTemplate = 285;

    static void AddBodyArmourEnemyAuras(Player player, List<PassiveBuffAuras.Aura> auras)
    {
        if (ItemsOf(player).Items(PlayerInventories.BodyArmour).FirstOrDefault() is not { } armour
            || IsInactive(player, armour.Id)) return;
        var mods = ItemsFor(player).Mods;
        if (ItemModStats.ModifierStatValue(armour.Item, mods, Stat.LocalDisplayNearbyEnemiesCannotCrit) > 0)
            auras.Add(new(GarbCriticalTemplate, "NearbyEnemiesCannotCritUnique__1", GarbCriticalBuff, 60, [3], []));
    }

    static void AddHelmetEnemyAuras(Player player, List<PassiveBuffAuras.Aura> auras)
    {
        if (ItemsOf(player).Items(PlayerInventories.Helmet).FirstOrDefault() is not { } helmet
            || IsInactive(player, helmet.Id)) return;
        var mods = ItemsFor(player).Mods;
        foreach (var (display, applied, template, buff, name) in HelmetEnemyAuras)
            if (ItemModStats.LocalValue(helmet.Item, mods, display) is int value and not 0)
                auras.Add(new(template, name, buff, 60, [3], [(applied, value)]));
    }

    sealed class AllyEquipmentEnemyAuraState
    {
        public (ushort Buff, uint Stat, int Value)[] HelmetAuras = [];
        public bool GarbNoCrit;
    }

    static readonly RuleTable<GameArea, Dictionary<uint, AllyEquipmentEnemyAuraState>> AllyEquipmentEnemyAurasByArea = new();

    /// <summary>Extracts influenced-helmet nearby-enemy auras and Garb of the Ephemeral's no-crit aura from an ally's
    /// equipped helmet and body armour.</summary>
    public static ((ushort Buff, uint Stat, int Value)[] HelmetAuras, bool GarbNoCrit) ReadAllyEquipmentEnemyAuras(
        Item? helmet, Item? bodyArmour, ModCatalog mods)
    {
        List<(ushort Buff, uint Stat, int Value)>? found = null;
        if (helmet is not null)
            foreach (var (display, applied, _, buff, _) in HelmetEnemyAuras)
                if (ItemModStats.LocalValue(helmet, mods, display) is int value and not 0)
                    (found ??= []).Add((buff, applied, value));
        bool garb = bodyArmour is not null
            && ItemModStats.ModifierStatValue(bodyArmour, mods, Stat.LocalDisplayNearbyEnemiesCannotCrit) > 0;
        return (found is null ? [] : [.. found], garb);
    }

    /// <summary>Projects influenced-helmet and Garb of the Ephemeral enemy auras around an allied Mercenary or Animate
    /// Guardian's own position (radius 60), merging non-stacking with the player's own passive enemy auras.</summary>
    public static void SyncAllyEquipmentEnemyAuras(Player player, uint entityId,
        (ushort Buff, uint Stat, int Value)[] helmetAuras, bool garbNoCrit)
    {
        if (player.Frames.Area is not { } area) return;
        bool active = !InTown(player) && (helmetAuras.Length > 0 || garbNoCrit);
        var map = AllyEquipmentEnemyAurasByArea.GetOrCreateValue(area);
        map.TryGetValue(entityId, out var existing);
        if (!active && existing is null) return;
        bool changed = existing is null
            || existing.GarbNoCrit != garbNoCrit
            || !existing.HelmetAuras.AsSpan().SequenceEqual(helmetAuras);
        var state = existing ?? (map[entityId] = new());
        state.HelmetAuras = active ? helmetAuras : [];
        state.GarbNoCrit = active && garbNoCrit;
        if (!active) map.Remove(entityId);

        void Refresh(EntityId id)
        {
            if (player.Area.Monsters.GetValueOrDefault(id.Value) is not { } target) return;
            bool inside = active && InZone(player, entityId, ZoneKind.AllyEquipmentEnemyAura, 1, id.Value);
            Dictionary<uint, int>? passiveStats = null;
            if (inside && state.HelmetAuras.Length > 0)
            {
                passiveStats = new Dictionary<uint, int>(state.HelmetAuras.Length);
                foreach (var (_, sKey, sVal) in state.HelmetAuras)
                {
                    if (!passiveStats.TryGetValue(sKey, out int cur)) passiveStats[sKey] = sVal;
                    else if (sVal < 0 || cur < 0) passiveStats[sKey] = Math.Min(cur, sVal);
                    else passiveStats[sKey] = Math.Max(cur, sVal);
                }
            }
            SetPassiveEnemyAuraStats(target, entityId, passiveStats);
            foreach (var (_, _, _, buff, _) in HelmetEnemyAuras)
            {
                bool hasBuff = inside && Array.Exists(state.HelmetAuras, a => a.Buff == buff);
                if (hasBuff)
                {
                    target.PlayerAuras[(entityId, buff)] = 1;
                    player.Area.Buffs.Keep(id.Value, new(buff, entityId));
                }
                else if (target.PlayerAuras.Remove((entityId, buff)) || player.Area.Buffs.Has(id.Value, buff, entityId))
                    player.Area.Buffs.Clear(id.Value, buff, entityId);
            }
            if (inside && state.GarbNoCrit)
            {
                target.PlayerAuras[(entityId, GarbCriticalBuff)] = 1;
                player.Area.Buffs.Keep(id.Value, new(GarbCriticalBuff, entityId, Values: [1u]));
            }
            else if (target.PlayerAuras.Remove((entityId, GarbCriticalBuff))
                || player.Area.Buffs.Has(id.Value, GarbCriticalBuff, entityId))
                player.Area.Buffs.Clear(id.Value, GarbCriticalBuff, entityId);
        }

        var rules = new ZoneRules(ReachesHostileMonsters(player, body: false), new(entityId), Refresh);
        SyncZones(player, entityId, ZoneKind.AllyEquipmentEnemyAura, active ? [(1u, 60, default)] : [], rules);
        if (active && changed)
            foreach (var id in ZoneMembers(player, entityId, ZoneKind.AllyEquipmentEnemyAura, 1))
                Refresh(id);
    }

    public static void ClearAllyEquipmentEnemyAuras(Player player, uint entityId) =>
        SyncAllyEquipmentEnemyAuras(player, entityId, [], garbNoCrit: false);

    static void SyncGuardianEquipmentEnemyAuras(Player player, GolemState.Golem guardian)
    {
        if (guardian.Definition.Kind != "AnimatedGuardian") return;
        var helmet = guardian.Equipment.GetValueOrDefault(PlayerInventories.Helmet);
        var armour = guardian.Equipment.GetValueOrDefault(PlayerInventories.BodyArmour);
        var (helmetAuras, garbNoCrit) = ReadAllyEquipmentEnemyAuras(helmet, armour, ItemsFor(player).Mods);
        SyncAllyEquipmentEnemyAuras(player, guardian.Id, helmetAuras, garbNoCrit);
    }

    // The player's own side of the step: what every monster's step reads. Its Hash changes when any of it does.
    sealed record EnemyDebuffScope(bool Alive, IReadOnlyList<PassiveBuffAuras.Aura> Auras, ushort? PrideBuff, ushort PrideSkill, (int Min, int Max) PrideValues,
        int FleshRadius, int FleshPhysical, int? LightningEquals, bool ZeroChaosResistance,
        int? RamakoFireDotResist, bool SettlingAsh, int ChampionTauntRadius,
        int PerAilmentType, CurseAura[] Curses, FlaskCurseAura[] FlaskCurses, IReadOnlyDictionary<uint, int>? CurseStats,
        uint[] CursedCorpses, bool MarkBlind, IReadOnlyDictionary<ushort, double>? Impurities,
        IReadOnlyDictionary<uint, int>? ChillStats, int ChillRadius, IReadOnlyDictionary<uint, int>? FlaskShockStats,
        (int Fire, int Cold, int Lightning) NearbyExposures, int SolarisExposure,
        int TotemDamageTaken, TotemState.Totem[] SurveillanceTotems, int FortifyDamageTaken, bool TrackPresence, bool Maddening,
        int TyrantResistance, bool Malediction, bool BlindMalediction, int LifeReserved, int MineTaken, int MineDealt, uint[] SabotageMines, int Hash, int AreaWideHash);

    static readonly uint[] CurseHashStats =
    [
        Stat.HasCurseLimitEqualToMaximumPowerCharges,
        Stat.NumberOfAdditionalCursesAllowed,
        Stat.MaxPowerCharges,
        Stat.KeystoneHexMaster,
        Stat.IgnoreHexproof,
        Stat.ChanceToIgnoreHexproofPct,
        Stat.TemporalChainsIgnoresHexproof,
        Stat.PunishmentIgnoresHexproof,
        Stat.EnfeebleIgnoresHexproof,
        Stat.VulnerabilityIgnoresHexproof,
        Stat.ElementalWeaknessIgnoresHexproof,
        Stat.FireWeaknessIgnoresHexproof,
        Stat.ColdWeaknessIgnoresHexproof,
        Stat.LightningWeaknessIgnoresHexproof,
        Stat.ChaosWeaknessIgnoresHexproof,
        Stat.ChillingAreasAlsoGrantCurseEffectPlusPct,
        Stat.CurseEffectPlusPct,
        Stat.NonCurseAuraEffectPlusPct,
        Stat.CurseAuraSkillAreaOfEffectPlusPct,
        Stat.SupportBlasphemyCurseEffectPlusPctFinal,
        Stat.SupportHextouchCurseEffectPlusPctFinal,
        Stat.Of("hex_effect_+%"),
        Stat.Of("mark_effect_+%"),
        Stat.MarkSkillsCurseEffectPlusPct,
        Stat.MarkSkillsCurseEffectPlusPctWhileAffectedByElusive,
        Stat.CursePillarCurseEffectPlusPctFinal,
        Stat.TargetsAreUnaffectedByYourHexes,
        Stat.CurseDurationPlusPct,
        Stat.CurseSkillEffectDurationPlusPct,
        Stat.EnemiesYouCurseCannotRechargeEnergyShield,
        Stat.EnemiesDamageTakenPlusPctWhileCursed,
        Stat.EnemiesCursedByYouHaveLifeRegenerationRatePlusPct,
        Stat.EnemiesPacifiedByYouTakePlusPctDamage,
        Stat.EnemiesYouCurseHave15PctHinder,
        Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct,
        Stat.HinderEnemyChaosDamageTakenPlusPct,
        Stat.EnemiesYouCurseAreUnnerved,
        Stat.HexedEnemiesCannotDealCriticalStrikes,
        Stat.EatSoulAfterHex90PctCurseExpire,
        Stat.WhileCurseIs50PctExpiredCurseEffectPlusPct,
        Stat.WhileCurseIs33PctExpiredMalediction,
        Stat.BlindEffectPlusPct,
        Stat.Of("hexes_ignore_hexproof"),
    ];

    static void HashCurseStats(ref HashCode hash, Player player, IReadOnlyDictionary<uint, int> stats)
    {
        for (int i = 0; i < CurseHashStats.Length; i++)
            hash.Add(stats.GetValueOrDefault(CurseHashStats[i]));
        hash.Add(Quantities.Version);
        hash.Add(CurseLimit(player, stats));
    }

    static (ulong H1, ulong H2) ComputePassivesHash(Player player)
    {
        ulong h1 = 14695981039346656037UL, h2 = 0x9e3779b97f4a7c15UL;
        void Mix(ulong v)
        {
            h1 = (h1 ^ v) * 1099511628211UL;
            h2 = ((h2 << 7) | (h2 >> 57)) ^ (v * 0xbf58476d1ce4e5b9UL);
        }
        Mix(0x101);
        foreach (ushort id in player.Character.Passives) Mix(id);
        Mix(0x202);
        foreach (ushort id in player.Character.MainAscendancy.Allocated) Mix(id);
        Mix(0x303);
        foreach (ushort id in player.Character.DescendancyNodes) Mix(id);
        Mix(0x404);
        foreach (ushort id in player.Character.ClusterPassives) Mix(id);
        return (h1, h2);
    }

    static (ushort[] Nodes, IReadOnlyList<PassiveBuffAuras.Aura> Auras) CachedEnemyAuraNodes(Player player, DebuffSteps steps, bool hardMode)
    {
        var c = player.Character;
        var items = ItemsOf(player);
        long itemChanges = items.Changes, itemMutations = items.Mutations, gemContent = items.GemContent,
            grantedRev = GameEvents.GrantedPassives.Revision, modsRev = ItemsFor(player).Mods.Revision,
            extraModsRev = GameEvents.ItemExtraMods.Revision, sourceRev = SourceRevisionClock.Value;
        int tattooRev = c.TattooRevision, dataRev = GameData.Current.Revision;
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        var (h1, h2) = ComputePassivesHash(player);
        var cached = Volatile.Read(ref steps.CachedAura);
        if (cached is not null
            && cached.HardMode == hardMode
            && ReferenceEquals(cached.Items, items)
            && cached.ItemChanges == itemChanges
            && cached.ItemMutations == itemMutations
            && cached.GemContent == gemContent
            && cached.GrantedPassivesRev == grantedRev
            && cached.TattooRevision == tattooRev
            && cached.GameDataRevision == dataRev
            && cached.ModsRevision == modsRev
            && cached.ExtraModsRevision == extraModsRev
            && cached.SourceRevision == sourceRev
            && ReferenceEquals(cached.Inactive, inactive)
            && cached.ClassRow == c.ClassRow
            && cached.MainAscSelection == c.MainAscendancy.Selection
            && cached.PassivesCount == c.Passives.Count
            && cached.AscCount == c.MainAscendancy.Allocated.Count
            && cached.DescCount == c.DescendancyNodes.Count
            && cached.ClusterCount == c.ClusterPassives.Count
            && cached.Hash1 == h1
            && cached.Hash2 == h2)
            return (cached.Nodes, cached.Auras);

        ushort[] nodes = [.. c.Passives, .. c.MainAscendancy.Allocated, .. JewelAllocatedNodes(player),
            .. c.DescendancyNodes, .. AllocatedClusterNotableGraphIds(player),
            .. AnointPassives.GrantedFor(player), .. ForbiddenPassives.GrantedArrayFor(player)];
        var auras = PassiveBuffAuras.EnemyAurasFor(nodes, hardMode, EnemyAuraActs);
        Volatile.Write(ref steps.CachedAura, new DebuffSteps.CachedAuraSnapshot(
            nodes, auras, hardMode, items,
            itemChanges, itemMutations, gemContent, grantedRev,
            tattooRev, dataRev, modsRev, extraModsRev,
            sourceRev,
            inactive, c.ClassRow, c.MainAscendancy.Selection,
            c.Passives.Count, c.MainAscendancy.Allocated.Count, c.DescendancyNodes.Count, c.ClusterPassives.Count,
            h1, h2));
        return (nodes, auras);
    }

    static void SetNearbyLifeReservation(Player player, uint id, SpawnedMonster m, int pct)
    {
        int clamped = Math.Clamp(pct, 0, 99);
        int current = 0;
        if (m.HasSourceValues)
            foreach (var (source, value) in m.SourceValues(NearbyLifeReservationSourceKey))
                if (source == player.Id) { current = value; break; }
        if (current == clamped && (!m.Dead ? (clamped == 0 || m.LifeReservedPct >= clamped) : m.LifeReservedPct == 0)) return;
        m.SetSourceValue(player.Id, NearbyLifeReservationSourceKey, clamped);
        SyncNearbyLifeReservation(player, id, m);
    }

    // "Nearby Enemy Monsters have at least X% of Life Reserved": take the largest active source across all players.
    static void SyncNearbyLifeReservation(Player player, uint id, SpawnedMonster m)
    {
        int effective = 0;
        if (!m.Dead && m.HasSourceValues)
            foreach (var (_, value) in m.SourceValues(NearbyLifeReservationSourceKey))
                if (value > effective) effective = value;
        effective = Math.Clamp(effective, 0, 99);
        m.LifeReservedPct = effective;
        if (effective > 0 && !m.Dead) player.Area.Buffs.Keep(id, new(LifeReservationBuffRow, id, Values: [(uint)effective]));
        else if (player.Area.Buffs.Has(id, LifeReservationBuffRow, id)) player.Area.Buffs.Clear(id, LifeReservationBuffRow, id);
    }

    static void ClearNearbyLifeReservationOnDeathLocked(GameArea area, uint id, SpawnedMonster m)
    {
        if (m.HasSourceValues && m.HasSourceValue(NearbyLifeReservationSourceKey))
        {
            uint[] sources = [.. m.SourceValues(NearbyLifeReservationSourceKey).Select(e => e.Source)];
            foreach (uint source in sources) m.SetSourceValue(source, NearbyLifeReservationSourceKey, 0);
        }
        if (m.LifeReservedPct > 0) m.LifeReservedPct = 0;
        if (id != 0 && area.Buffs.Has(id, LifeReservationBuffRow, id)) area.Buffs.Clear(id, LifeReservationBuffRow, id);
    }

    static void ClearMaledictionOnDeathLocked(GameArea area, uint id, SpawnedMonster m)
    {
        if (m.HasSourceValues && m.HasSourceValue(NearbyMaledictionSourceKey))
        {
            uint[] sources = [.. m.SourceValues(NearbyMaledictionSourceKey).Select(e => e.Source)];
            foreach (uint source in sources) m.SetSourceValue(source, NearbyMaledictionSourceKey, 0);
        }
        ClearBlindMaledictionOnDeath(m);
        if (id != 0 && area.Buffs.Has(id, MaledictionBuffRow, id)) area.Buffs.Clear(id, MaledictionBuffRow, id);
    }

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
        if (alive && !InTown(player))
        {
            AddHelmetEnemyAuras(player, auras);
            AddBodyArmourEnemyAuras(player, auras);
        }
        int crushRage = playerStats.GetValueOrDefault(Stat.NearbyEnemiesAreCrushedWhileYouHaveXRage);
        if (alive && crushRage > 0 && playerStats.GetValueOrDefault(Stat.CurrentRage) >= crushRage)
            auras.Add(new(0, "EnemiesCrushedWithRage", CrushedBuffRow, 30, [3], []));
        bool statNearbyChill = playerStats.GetValueOrDefault(Stat.NearbyEnemiesAreChilled) != 0
            || playerStats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemiesAreChilled) != 0;
        int chillRadius = Math.Max(BrineKingChillRadius(player), Math.Max(statNearbyChill ? 30 : 0, passiveChillRadius));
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
        int solarisRadius = SolarisExposureRadius(player);
        int solarisExposure = solarisRadius > 0
            ? InflictedExposure(playerStats.GetValueOrDefault, DamageType.Fire, DefaultExposure) : 0;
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
        bool cursing = alive && !InTown(player);
        var flaskCurses = cursing ? FlaskCurseAuras(player, playerStats, now) : [];
        if (curseStats is null && flaskCurses.Length > 0) curseStats = playerStats;
        bool nearbyFlaskShock = cursing && HasFlaskNearbyShock(player, playerStats, now);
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
        bool maddening = MaddeningPresenceActive(player, now);
        bool trackPresence = alive
            && (StatOf(playerStats, Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPerSecondInYourPresenceUpTo100Pct) > 0
                || StatOf(playerStats, Stat.GladiatorDamageVsRareUniqueEnemiesPlusPctFinalPer2SecondsInYourPresenceUpTo50Pct) > 0);
        int totemDamageTaken = cursing ? playerStats.GetValueOrDefault(Stat.TotemsNearbyEnemiesDamageTakenPlusPct) : 0;
        int perPair = cursing ? playerStats.GetValueOrDefault(Stat.NearbyEnemiesPhysicalDamageTakenPlusPctPer2fortificationOnYou) : 0;
        int fortifyDamageTaken = perPair == 0 ? 0 : ActorScale.Saturate((long)perPair
            * (EvaluateFortificationLocked(player, now, playerStats).Value.Current / 2));
        TotemState.Totem[] surveillance = totemDamageTaken == 0 ? [] : [.. player.Totems.Living(now)];
        if (surveillance.Length > 0 || steps.HadSurveillanceTotems)
            SyncZones(player, player.Id, ZoneKind.SurveillanceTotems, surveillance.Select(t => (t.Id, 30, t.At)),
                new(ReachesHostileMonsters(player, body: false), Changed: id => MonsterDebuffsChanged(player, id.Value)));
        steps.HadSurveillanceTotems = surveillance.Length > 0;
        // Mine Mastery: each armed mine of the player's marks the enemies near it (a per-mine zone, like the totems').
        int mineTaken = cursing ? Math.Max(0, playerStats.GetValueOrDefault(Stat.SabotuerMinesApplyDamageTakenPlusPctToNearbyEnemiesUpTo10Pct)) : 0;
        int mineDealt = cursing ? Math.Max(0, -playerStats.GetValueOrDefault(Stat.SabotuerMinesApplyDamagePlusPctToNearbyEnemiesUpToMinus10Pct)) : 0;
        uint[] mines = mineTaken == 0 && mineDealt == 0 ? []
            : [.. player.Placed.All.Values
                .Where(p => p.Mine && (p.Landed || now >= p.LandAt) && p.Armed <= now && p.Until > now).Select(p => p.Id)];
        if (mines.Length > 0 || steps.HadSabotageMines)
            SyncZones(player, player.Id, ZoneKind.SabotageMines,
                mines.Select(id => (id, SabotageMineRadius, player.Placed.All[id].At)),
                new(ReachesHostileMonsters(player, body: false), Changed: id => MonsterDebuffsChanged(player, id.Value)));
        steps.HadSabotageMines = mines.Length > 0;
        bool zeroChaosResistance = cursing && playerStats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemyNoChaosDamageResistance) != 0;
        bool malediction = cursing && playerStats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemiesHaveMalediction) != 0;
        bool blindMalediction = cursing && playerStats.GetValueOrDefault(Stat.EnemiesBlindedByYouHaveMalediction) != 0;
        int lifeReserved = cursing ? playerStats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemyLifeReservedByStatPct) : 0;
        KeepChillingAreaLightning(player, cursing ? playerStats.GetValueOrDefault(Stat.ChillingAreasAlsoGrantLightningDamageTakenPlusPct) : 0);
        // Who each aura reaches follows the walkers' moves; entering or leaving one steps that monster.
        SyncZones(player, player.Id, EnemyAuraZones, !alive ? []
            : [.. auras.Select(a => ((uint)a.Definition, a.Radius, here)),
                .. flesh is not null ? [(FleshZone, fleshRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. nearbyChill ? [(NearbyChillZone, chillRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. nearbyFlaskShock ? [(NearbyFlaskShockZone, FlaskNearbyRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. tyrantResistance < 0 ? [(TyrantCrownZone, UniqueNearbyAuraRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. lightningEquals is not null ? [(DoryaniZone, DoryaniAuraRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. zeroChaosResistance ? [(OriginalSinZone, OriginalSinAuraRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. malediction ? [(MaledictionZone, MaledictionAuraRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. lifeReserved > 0 ? [(LifeReservationZone, LifeReservationAuraRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. ramakoFireDotResist is not null ? [(RamakoZone, RamakoRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. settlingAsh ? [(SettlingAshZone, SettlingAshRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. championTauntRadius > 0 ? [(ChampionTauntZone, championTauntRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. maddening ? [(MaddeningPresenceZone, MaddeningPresenceRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. trackPresence ? [(PresenceZone, PresenceRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. blindRadius is int blindAt and > 0 ? [(BlindZone, blindAt, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. aegisReach > 0 ? [(AegisBlindZone, aegisReach, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. solarisExposure < 0 ? [(SolarisExposureZone, solarisRadius, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. nearbyExposures.Fire < 0 ? [(NearbyFireExposureZone, 30, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. nearbyExposures.Cold < 0 ? [(NearbyColdExposureZone, 30, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. nearbyExposures.Lightning < 0 ? [(NearbyLightningExposureZone, 30, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. fortifyDamageTaken != 0 ? [(FortifyTakenZone, 30, here)] : Array.Empty<(uint, int, (int, int))>(),
                .. cursing ? curses.Select(c => (CurseZone + c.Aura.SkillId, c.Radius, here)) : Array.Empty<(uint, int, (int, int))>(),
                .. cursing ? flaskCurses.Select(c => (c.Effect == "Despair" ? FlaskDespairZone : FlaskVulnerabilityZone, c.Radius, here)) : Array.Empty<(uint, int, (int, int))>()],
            new(ReachesHostileMonsters(player, body: false), new EntityId(player.Id), id => MonsterDebuffsChanged(player, id.Value)));
        SyncDrowningDomain(player, cursing && playerStats.GetValueOrDefault(Stat.LocalDisplayTriggerBrineRotAuraOnGainSkill) != 0, here);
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
        hash.Add(nearbyExposures); hash.Add(solarisExposure); hash.Add(solarisRadius);
        hash.Add(tyrantResistance);
        hash.Add(ramakoFireDotResist); hash.Add(settlingAsh); hash.Add(championTauntRadius);
        hash.Add(totemDamageTaken);
        hash.Add(fortifyDamageTaken);
        foreach (var totem in surveillance) hash.Add(totem.Id);
        // Not the mine ids: a mine's zone entering or leaving steps just the monsters near it (the zone callbacks).
        hash.Add(mineTaken); hash.Add(mineDealt);
        if (mines.Length != 0) hash.Add(Quantities.Version);
        if (nearbyChill)
        {
            hash.Add(playerStats.GetValueOrDefault(Stat.VirtualChillEffectPlusPct));
            hash.Add(playerStats.GetValueOrDefault(Stat.ElementalistChillMaximumMagnitudeOverride));
            hash.Add(playerStats.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfChill));
        }
        hash.Add(pride?.Buff); hash.Add(pride?.SkillId); hash.Add(prideValues); hash.Add(fleshRadius); hash.Add(fleshPhysical); hash.Add(lightningEquals); hash.Add(zeroChaosResistance); hash.Add(malediction); hash.Add(blindMalediction); hash.Add(lifeReserved);
        if (impurities is not null)
            foreach (var (row, until) in impurities) { hash.Add(row); hash.Add(until); }
        hash.Add(nearbyFlaskShock);
        if (nearbyFlaskShock)
        {
            hash.Add(playerStats.GetValueOrDefault(Stat.VirtualShockEffectPlusPct));
            hash.Add(playerStats.GetValueOrDefault(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal));
            hash.Add(playerStats.GetValueOrDefault(Stat.ShockMaximumMagnitudePlus));
            hash.Add(playerStats.GetValueOrDefault(Stat.UniqueVoltaxicRiftShockMaximumMagnitudeOverride));
            hash.Add(playerStats.GetValueOrDefault(Stat.RaiderShockMaximumEffectOverridePct));
            hash.Add(playerStats.GetValueOrDefault(Stat.EnemiesYouShockCastSpeedPlusPct));
            hash.Add(playerStats.GetValueOrDefault(Stat.EnemiesYouShockMovementSpeedPlusPct));
        }
        // A curse aura's application reads the player's curse-relevant stats (not object identity).
        foreach (var c in curses)
        {
            hash.Add(c.Aura.SkillId);
            hash.Add(c.Aura.Level);
            hash.Add(c.Aura.Quality);
            hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(c.Gem));
            hash.Add(c.Radius);
            hash.Add(c.MadnessSeconds);
            hash.Add(c.Aura.PerAuraEffectPct);
            if (curseStats is not null && NamedCurseEffect(CurseCatalog.Family(c.Aura.EffectId)) is uint namedStat)
                hash.Add(curseStats.GetValueOrDefault(namedStat));
        }
        foreach (var c in flaskCurses)
        {
            hash.Add(c.Effect);
            hash.Add(c.Level);
            hash.Add(c.Radius);
            if (curseStats is not null && NamedCurseEffect(CurseCatalog.Family(c.Effect)) is uint namedStat)
                hash.Add(curseStats.GetValueOrDefault(namedStat));
        }
        if (curseStats is not null) HashCurseStats(ref hash, player, curseStats);
        bool markBlind = alive && StatOf(playerStats, Stat.EnemiesNearMarkedEnemyAreBlinded) > 0;
        var areaWide = new HashCode();
        areaWide.Add(alive);
        areaWide.Add(InTown(player));
        areaWide.Add(player.EnemyDebuffs.TauntedDamageTakenPct);
        areaWide.Add(perAilmentType);
        areaWide.Add(blindMalediction);
        areaWide.Add(markBlind);
        areaWide.Add(cursedCorpses.Count);
        foreach (var cc in cursedCorpses) areaWide.Add(cc.Id);
        return new(alive, auras, pride?.Buff, pride?.SkillId ?? 0, prideValues, fleshRadius, fleshPhysical, lightningEquals, zeroChaosResistance,
            ramakoFireDotResist, settlingAsh, championTauntRadius, perAilmentType, curses, flaskCurses, curseStats,
            [.. cursedCorpses.Select(c => c.Id)], markBlind,
            impurities, nearbyChill ? playerStats : null, chillRadius, nearbyFlaskShock ? playerStats : null, nearbyExposures, solarisExposure,
            totemDamageTaken, surveillance, fortifyDamageTaken, trackPresence, maddening, tyrantResistance, malediction, blindMalediction, lifeReserved, mineTaken, mineDealt, mines,
            hash.ToHashCode(), areaWide.ToHashCode());
    }

    public static async Task EnemyDebuffsTick(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
        var steps = DebuffStepsOf.GetValue(player, static owner => new(owner));
        bool hardMode = LeagueFor(player).HardMode;
        // Outside the lock: the first call loads the aura table from PassiveSkills.
        CachedEnemyAuraNodes(player, steps, hardMode);
        await Send(player, [], null, atGate: () =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea) return null;
            now = AreaTime(player);
            bool currentHardMode = LeagueFor(player).HardMode;
            var (currentNodes, current) = CachedEnemyAuraNodes(player, steps, currentHardMode);
            if (!CurrentGameWork) return null;
            var scope = PrepareEnemyDebuffs(player, now, current, currentNodes, currentHardMode, steps);
            uint[] ids;
            lock (steps.Gate)
            {
                bool fullScan = !steps.Stepped || steps.AreaWideScope != scope.AreaWideHash;
                bool scopeChanged = fullScan || steps.Scope != scope.Hash;
                (steps.Scope, steps.AreaWideScope, steps.Stepped) = (scope.Hash, scope.AreaWideHash, true);
                if (fullScan)
                {
                    var allIds = new HashSet<uint>(player.Area.Monsters.Count + steps.NearbyChills.Count + steps.NearbyFlaskShocks.Count);
                    foreach (uint id in player.Area.Monsters.Keys) allIds.Add(id);
                    foreach (uint id in steps.NearbyChills.Keys) allIds.Add(id);
                    foreach (uint id in steps.NearbyFlaskShocks.Keys) allIds.Add(id);
                    foreach (uint id in player.Area.DormantRoster.Keys) allIds.Add(id);
                    ids = allIds.Count == 0 ? [] : [.. allIds];
                }
                else if (scopeChanged)
                {
                    // Only zone-bound aura/curse/radius/value state changed: step monsters inside active zones or previously touched.
                    var affected = new HashSet<uint>(steps.Changed);
                    foreach (uint id in steps.Touched) affected.Add(id);
                    foreach (uint id in steps.NearbyChills.Keys) affected.Add(id);
                    foreach (uint id in steps.NearbyFlaskShocks.Keys) affected.Add(id);
                    void AddZoneMembers(ZoneKind kind, uint zoneKey)
                    {
                        foreach (var eid in ZoneMembers(player, player.Id, kind, zoneKey)) affected.Add(eid.Value);
                    }
                    foreach (var a in scope.Auras) AddZoneMembers(EnemyAuraZones, a.Definition);
                    if (scope.FleshRadius > 0) AddZoneMembers(EnemyAuraZones, FleshZone);
                    if (scope.ChillStats is not null) AddZoneMembers(EnemyAuraZones, NearbyChillZone);
                    if (scope.FlaskShockStats is not null) AddZoneMembers(EnemyAuraZones, NearbyFlaskShockZone);
                    if (scope.TyrantResistance < 0) AddZoneMembers(EnemyAuraZones, TyrantCrownZone);
                    if (scope.LightningEquals is not null) AddZoneMembers(EnemyAuraZones, DoryaniZone);
                    if (scope.ZeroChaosResistance) AddZoneMembers(EnemyAuraZones, OriginalSinZone);
                    if (scope.Malediction) AddZoneMembers(EnemyAuraZones, MaledictionZone);
                    if (scope.LifeReserved > 0) AddZoneMembers(EnemyAuraZones, LifeReservationZone);
                    if (scope.RamakoFireDotResist is not null) AddZoneMembers(EnemyAuraZones, RamakoZone);
                    if (scope.SettlingAsh) AddZoneMembers(EnemyAuraZones, SettlingAshZone);
                    if (scope.ChampionTauntRadius > 0) AddZoneMembers(EnemyAuraZones, ChampionTauntZone);
                    if (scope.Maddening) AddZoneMembers(EnemyAuraZones, MaddeningPresenceZone);
                    if (scope.TrackPresence) AddZoneMembers(EnemyAuraZones, PresenceZone);
                    AddZoneMembers(EnemyAuraZones, BlindZone);
                    AddZoneMembers(EnemyAuraZones, AegisBlindZone);
                    if (scope.SolarisExposure < 0) AddZoneMembers(EnemyAuraZones, SolarisExposureZone);
                    if (scope.NearbyExposures.Fire < 0) AddZoneMembers(EnemyAuraZones, NearbyFireExposureZone);
                    if (scope.NearbyExposures.Cold < 0) AddZoneMembers(EnemyAuraZones, NearbyColdExposureZone);
                    if (scope.NearbyExposures.Lightning < 0) AddZoneMembers(EnemyAuraZones, NearbyLightningExposureZone);
                    if (scope.FortifyDamageTaken != 0) AddZoneMembers(EnemyAuraZones, FortifyTakenZone);
                    foreach (var c in scope.Curses) AddZoneMembers(EnemyAuraZones, CurseZone + c.Aura.SkillId);
                    foreach (var c in scope.FlaskCurses) AddZoneMembers(EnemyAuraZones, c.Effect == "Despair" ? FlaskDespairZone : FlaskVulnerabilityZone);
                    foreach (var t in scope.SurveillanceTotems) AddZoneMembers(ZoneKind.SurveillanceTotems, t.Id);
                    foreach (var mid in scope.SabotageMines) AddZoneMembers(ZoneKind.SabotageMines, mid);
                    ids = affected.Count == 0 ? [] : [.. affected];
                }
                else
                {
                    ids = steps.Changed.Count == 0 ? [] : [.. steps.Changed];
                }
                steps.Changed.Clear();
            }
            var bytes = new List<byte>();
            var counts = new int[2];
            foreach (uint id in ids)
            {
                if (player.Area.Monsters.TryGetValue(id, out var m))
                {
                    bool touched = StepMonsterDebuffsLocked(player, scope, steps, id, m, now, bytes, counts);
                    lock (steps.Gate)
                    {
                        if (touched) steps.Touched.Add(id);
                        else steps.Touched.Remove(id);
                    }
                }
                else
                {
                    lock (steps.Gate) steps.Touched.Remove(id);
                    if (steps.NearbyChills.Remove(id, out var departed)) steps.RemoveNearbyChill(departed, now);
                    if (steps.NearbyFlaskShocks.Remove(id, out var departedShock)) steps.RemoveNearbyFlaskShock(departedShock, now);
                    if (player.Area.DormantRoster.TryGetValue(id, out var dormant))
                    {
                        ForgetMalignantMadnessSource(player, dormant, now);
                        if (dormant.HasSourceValues && dormant.HasSourceValue(player.Id, NearbyLifeReservationSourceKey))
                            SetNearbyLifeReservation(player, id, dormant, 0);
                        bool clearedDormantMalediction = RemoveBlindMaledictionOwner(dormant, player);
                        if (dormant.HasSourceValues && dormant.HasSourceValue(player.Id, NearbyMaledictionSourceKey))
                        {
                            dormant.SetSourceValue(player.Id, NearbyMaledictionSourceKey, 0);
                            clearedDormantMalediction = true;
                        }
                        if (clearedDormantMalediction) PresentMaledictionLocked(player, id, dormant, now);
                    }
                }
            }
            ReconcileBlinds(player, now, scope.CursedCorpses, scope.MarkBlind, counts);
            if (ServerTrace.Combat && counts[0] + counts[1] > 0)
                ServerLog.EnqueueDiagnostic($"[gateway] {player.Connection.Remote} enemy debuffs: " +
                    $"{counts[0]} added, {counts[1]} removed (t={now:0.000})");
            return bytes.Count == 0 ? null : [.. bytes];
        });
    }

    // One monster's share of the player's debuffs (see DebuffSteps), and its next wake.
    // Returns whether this monster retains any zone-bound debuff from this player and must stay in DebuffSteps.Touched.
    static bool StepMonsterDebuffsLocked(Player player, EnemyDebuffScope scope, DebuffSteps steps, uint id, SpawnedMonster m, double now,
        List<byte> bytes, int[] counts)
    {
        bool In(uint key) => InZone(player, player.Id, EnemyAuraZones, key, id);
        StepCursesLocked(player, scope.Curses, scope.FlaskCurses, scope.CurseStats, id, m, now,
            skill => In(CurseZone + skill), effect => In(effect == "Despair" ? FlaskDespairZone : FlaskVulnerabilityZone));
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
                bool wasChilled = !alreadyChilled && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0;
                bool applied = m.Ailments.KeepPermanentAura(MonsterElementalAilments.Kind.Chill, steps.ChillSource,
                    now, chill.GetValueOrDefault, name => m.Effects[name]);
                if (applied)
                {
                    steps.NearbyChills[id] = m;
                    if (!alreadyChilled)
                    {
                        player.RecentEvents.Record(StatConditions.ChilledEnemy, now);
                        if (!wasChilled) RecoverLifeOnNewChillLocked(player, m, chill);
                    }
                }
                else steps.NearbyChills.Remove(id);
                RecordGlacialCageAuraChill(m, player.Id, steps.ChillSource, now, applied ? double.PositiveInfinity : now,
                    chill.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfChill));
            }
        }
        if (steps.NearbyFlaskShocks.Count != 0 || scope.FlaskShockStats is not null)
        {
            bool covered = living && scope.FlaskShockStats is not null && In(NearbyFlaskShockZone);
            if (steps.NearbyFlaskShocks.TryGetValue(id, out var previousShock) && (!covered || !ReferenceEquals(m, previousShock)))
            {
                steps.RemoveNearbyFlaskShock(previousShock, now);
                steps.NearbyFlaskShocks.Remove(id);
            }
            if (covered && scope.FlaskShockStats is { } shockStats)
            {
                bool alreadyShocked = steps.NearbyFlaskShocks.ContainsKey(id);
                if (m.Ailments.KeepPermanentAura(MonsterElementalAilments.Kind.Shock, steps.FlaskShockSource,
                    now, shockStats.GetValueOrDefault, name => m.Effects[name], stated: 10,
                    rules: MonsterShockRules(shockStats.GetValueOrDefault)))
                {
                    steps.NearbyFlaskShocks[id] = m;
                    if (!alreadyShocked) player.RecentEvents.Record(StatConditions.ShockedEnemy, now);
                }
                else
                    steps.NearbyFlaskShocks.Remove(id);
            }
        }
        bool anyExposure = false;
        for (int i = 0; i < ExposureTypes.Length; i++)
        {
            int val = i switch
            {
                0 => scope.NearbyExposures.Fire,
                1 => scope.NearbyExposures.Cold,
                _ => scope.NearbyExposures.Lightning,
            };
            int covered = living && val < 0 && In(NearbyExposureZones[i]) ? val : 0;
            if (i == 0 && living && scope.SolarisExposure < 0 && In(SolarisExposureZone))
                covered = Math.Min(covered, scope.SolarisExposure);
            if (covered < 0) anyExposure = true;
            if (SetNearbyExposure(m, i, player.Id, covered, out bool newlyApplied)
                && newlyApplied)
                player.RecentEvents.Record("inflicted_exposure", now);
        }
        bool anyAsh = living && scope.SettlingAsh && In(SettlingAshZone);
        SetNearbyAsh(m, player.Id, anyAsh, now);
        bool anyChampionTaunt = living && scope.ChampionTauntRadius > 0 && In(ChampionTauntZone);
        if (anyChampionTaunt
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
        double unnerveUntil = Math.Max(m.UnnervedUntil, m.HasCurses ? m.Curses.UnnerveUntil(now) : double.NegativeInfinity);
        if (!Timed(ref unnerveUntil, ref m.UnnerveShownUntil, ref m.UnnerveBuff, UnnervedBuffRow, null))
            m.UnnervedUntil = double.NegativeInfinity;
        Timed(ref m.CrushedUntil, ref m.CrushShownUntil, ref m.CrushBuff, CrushedBuffRow, null);
        Timed(ref m.MaimedUntil, ref m.MaimShownUntil, ref m.MaimBuff, MaimedBuffRow, null);
        double hinderUntil = Math.Max(Math.Max(m.HinderedUntil, m.TotemHinderedUntil),
            Math.Max(m.AbyssalHinderedUntil, BlightHinder(m, now).Until));
        hinderUntil = Math.Max(hinderUntil, CurseHinder(m, now).Until);
        if (m.WitherHinders is { } witherHinders)
        {
            witherHinders.RemoveAll(h => !living || h.Until <= now);
            if (witherHinders.Count == 0) m.WitherHinders = null;
            else hinderUntil = Math.Max(hinderUntil, witherHinders.Max(h => h.Until));
        }
        if (HasGrantedHinder(m)) hinderUntil = double.PositiveInfinity;   // no countdown while the source is near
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
            if (aura.Definition == AuraCatalog.PrideBuffRow)
            {
                // Retail sends Pride on enemies with SourceSkill and List = [minPct, maxPct] (e.g. [19, 39]).
                ushort prideTag = (ushort)(HashCode.Combine(scope.PrideSkill, scope.PrideValues.Min, scope.PrideValues.Max) & 0xFFFF);
                if (prideTag == 0) prideTag = 1;
                if (!m.PlayerAuras.TryGetValue((player.Id, aura.Definition), out ushort shown) || shown != prideTag)
                {
                    m.PlayerAuras[(player.Id, aura.Definition)] = prideTag;
                    player.Area.Buffs.Set(id, new(aura.Definition, player.Id, scope.PrideSkill,
                        List: [(uint)Math.Max(0, scope.PrideValues.Min), (uint)Math.Max(0, scope.PrideValues.Max)]));
                    counts[0]++;
                }
            }
            else if (!m.PlayerAuras.ContainsKey((player.Id, aura.Definition)))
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
                if (sKey == elementalKey && aura.Row != HelmetElementalTakenTemplate)
                {
                    elemental += sVal;
                    continue;
                }
                if (sKey == Stat.BasePhysicalDamagePctToConvertToFire || sKey == Stat.BaseFromEnemyPhysicalDamagePctToConvertToFire
                    || sKey == Stat.BaseCriticalStrikeMultiplierPlus || sVal == 0)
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
        int nearbyMines = 0;
        if (living && scope.SabotageMines.Length != 0)
            foreach (uint mine in scope.SabotageMines)
                if (InZone(player, player.Id, ZoneKind.SabotageMines, mine, id)) nearbyMines++;
        int mineTaken = (int)Math.Min(SabotageMineCap, (long)nearbyMines * scope.MineTaken);
        int mineDealt = (int)Math.Min(SabotageMineCap, (long)nearbyMines * scope.MineDealt);
        if (nearbyMines > 0 && Quantities.HasOverrides)
        {
            if (scope.MineTaken > 0)
                mineTaken = (int)Math.Clamp(Quantities.Of("wave12_mine_aura_damage_taken_pct", mineTaken, MineAuraInputs,
                    [scope.MineTaken, nearbyMines], LeagueFor(player)), 0, SabotageMineCap);
            if (scope.MineDealt > 0)
                mineDealt = -(int)Math.Clamp(Quantities.Of("wave12_mine_aura_enemy_damage_pct", -mineDealt, MineAuraInputs,
                    [-scope.MineDealt, nearbyMines], LeagueFor(player)), -SabotageMineCap, 0);
        }
        m.SetSourceValue(player.Id, SabotageMineDamageTaken, mineTaken);
        if (mineDealt > 0)
        {
            passiveStats ??= new Dictionary<uint, int>();
            passiveStats[Stat.DamagePlusPct] = passiveStats.GetValueOrDefault(Stat.DamagePlusPct) - mineDealt;
        }
        SetPassiveEnemyAuraStats(m, player.Id, passiveStats);
        ushort? prideBuff = living && scope.PrideBuff.HasValue && In(AuraCatalog.PrideBuffRow) ? scope.PrideBuff : null;
        int flesh = living && scope.FleshPhysical > 0 && In(FleshZone) ? scope.FleshPhysical : 0;
        StepPhysicalEnemyAuras(m, player, now, prideBuff, scope.PrideValues, flesh, scope.FleshRadius);
        bool anyMadness = living && scope.Maddening && In(MaddeningPresenceZone);
        double wake = StepMalignantMadnessLocked(player, m, scope.Curses, now, living, anyMadness);
        // Doryani's Prototype: the monsters in its zone keep his lightning resistance until they leave it, he dies or
        // takes the chest off (a hash change re-steps everyone). Offset keeps 0% distinct from SetSourceValue's removal.
        m.SetSourceValue(player.Id, LightningResistEqualsYours,
            living && scope.LightningEquals is int ownResist && In(DoryaniZone) ? ownResist + DoryaniResistOffset : 0);
        m.SetSourceValue(player.Id, TyrantCrownResistance, living && In(TyrantCrownZone) ? scope.TyrantResistance : 0);
        m.SetSourceValue(player.Id, OriginalSinZeroChaosResistance, living && scope.ZeroChaosResistance && In(OriginalSinZone) ? 1 : 0);
        bool maledicted = living && scope.Malediction && In(MaledictionZone);
        if (maledicted != (m.HasSourceValues && m.HasSourceValue(player.Id, NearbyMaledictionSourceKey)))
        {
            m.SetSourceValue(player.Id, NearbyMaledictionSourceKey, maledicted ? 1 : 0);
            PresentMaledictionLocked(player, id, m, now);
        }
        SyncBlindMaledictionLocked(player, id, m, now, hasStat: living && scope.BlindMalediction);
        int reserved = living && In(LifeReservationZone) ? scope.LifeReserved : 0;
        if (reserved > 0 || (m.HasSourceValues && m.HasSourceValue(player.Id, NearbyLifeReservationSourceKey))
            || (m.Dead && m.LifeReservedPct > 0))
            SetNearbyLifeReservation(player, id, m, reserved);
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
        bool anyPresence = scope.TrackPresence && living
            && m.Rarity is (MonsterRarity.Rare or MonsterRarity.Unique) && In(PresenceZone);
        m.StepPresence(player.Id, now, anyPresence);
        if (scope.PerAilmentType != 0 || m.HasSourceValues && m.HasSourceValue(player.Id, PerAilmentTypeTaken))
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
        Next(m.MaimedUntil); Next(m.HinderedUntil); Next(m.TotemHinderedUntil); Next(m.AbyssalHinderedUntil);
        Next(BlightHinder(m, now).Until);
        if (m.WitherHinders is { } hinders)
            foreach (var hinder in hinders) Next(hinder.Until);
        Next(m.CoveredInAshUntil); Next(m.DebilitatedUntil); Next(m.MaledictedUntil);
        if (living && scope.BlindMalediction && PlayerOwnsBlindOnMonster(player, id, m, now, out double ownedBlindUntil))
            Next(ownedBlindUntil);
        Next(m.CoveredInFrostUntil);
        foreach (double until in m.ExposureUntil) Next(until);
        foreach (var stack in m.Withered) Next(stack.Until);
        Next(Mania.StepLocked(id, m, now));
        Next(Barnacles.StepLocked(id, m, now));
        if (impaleStacks > 0) Next(impaleEarliest);
        foreach (var curse in m.Curses.Applications)
        {
            Next(curse.Until);
            Next(curse.AmplifiesAt);
            Next(curse.SoulAt);
            if (curse.Delayed is { } delayed) Next(delayed.StartsAt);
            Next(curse.MaledictionAt);
            Next(curse.LateHinderAt);
            Next(curse.GainsAt);
        }
        if (scope.Impurities is not null)
            foreach (var (row, until) in scope.Impurities)
                if (In(row)) Next(until);
        bool hasZoneDebuff = !m.Dead && m.Life > 0 && (m.PlayerAuras.Count > 0 || m.HasCurses || m.HasSourceValues
            || passiveStats is not null
            || steps.NearbyChills.ContainsKey(id) || steps.NearbyFlaskShocks.ContainsKey(id)
            || anyExposure || anyAsh || anyChampionTaunt
            || prideBuff.HasValue || flesh > 0 || anyMadness
            || (living && (elemental != 0 || consecrated != 0))
            || anyPresence
            || (MalignantMadness.TryGetValue(m, out var mmState) && (mmState.NearbyPresence.Contains(player) || mmState.ReadyAt.Count > 0)));
        if (!double.IsFinite(wake)) return hasZoneDebuff;
        lock (steps.Gate)
        {
            if (steps.Wakes.TryGetValue(id, out double asked) && asked > now && asked <= wake) return hasZoneDebuff;
            steps.Wakes[id] = wake;
        }
        AfterSeconds(player, wake - now + 1e-6, () =>
        {
            lock (steps.Gate) if (steps.Wakes.GetValueOrDefault(id) == wake) steps.Wakes.Remove(id);
            MonsterDebuffsChanged(player, id);
        });
        return hasZoneDebuff;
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

    readonly record struct CompanionPride(Player Owner, uint Id, int Radius, int Min, int Max, double Entered);
    static readonly RuleTable<SpawnedMonster, Dictionary<SpawnedMonster, CompanionPride>> CompanionPrideSources = new();

    public static void SetCompanionPrideLocked(Player owner, uint id, SpawnedMonster source, SpawnedMonster target,
        int radius, int minimum, int maximum, double now)
    {
        if (maximum <= 0)
        {
            if (CompanionPrideSources.TryGetValue(target, out var active) && active.Remove(source) && active.Count == 0)
                CompanionPrideSources.Remove(target);
            return;
        }
        var sources = CompanionPrideSources.GetOrCreateValue(target);
        double entered = sources.TryGetValue(source, out var previous) ? previous.Entered : now;
        sources[source] = new(owner, id, radius, minimum, maximum, entered);
    }

    static (double Pride, int Flesh) PhysicalEnemyAuraTaken(SpawnedMonster monster, double now, bool hit)
    {
        // Keep fixed scalar modifiers that a caller set independently of a player aura.
        double pride = SpectrePrideTaken(monster, now, double.IsNaN(monster.PrideSince) ? monster.PridePhysicalMore : 0);
        int flesh = hit && monster.FleshFrom is null ? monster.TakenFromPlayer.Physical : 0;
        if (CompanionPrideSources.TryGetValue(monster, out var companions))
            foreach (var (source, aura) in companions)
            {
                var owner = aura.Owner;
                if (source.Dead || owner.Closed || owner.LeavingArea || owner.PlayerLife == 0
                    || owner.Companion?.EntityId != aura.Id || !ReferenceEquals(owner.Area.Monsters.GetValueOrDefault(aura.Id), source)) continue;
                double at = double.IsNaN(now) ? AreaTime(owner) : now;
                if (Dist(source.Walk.Position(at), monster.Walk.Position(at)) <= aura.Radius)
                    pride = Math.Max(pride, AuraCatalog.PridePhysicalMore(aura.Min, aura.Max, at - aura.Entered));
            }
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

    // Algor Mortis: the players of an area whose Chilling Areas also grant increased Lightning Damage taken. A hit or a
    // burn asks where the monster stands then, so a monster that enters or leaves a Chilling Area needs no step.
    static readonly RuleTable<GameArea, ConcurrentDictionary<Player, int>> ChillingAreaLightning = new();
    static volatile bool AnyChillingAreaLightning;

    static void KeepChillingAreaLightning(Player player, int pct)
    {
        if (pct > 0) { AnyChillingAreaLightning = true; ChillingAreaLightning.GetOrCreateValue(player.Area)[player] = pct; }
        else if (ChillingAreaLightning.TryGetValue(player.Area, out var players)) players.TryRemove(player, out _);
    }

    /// <summary>The increased Lightning Damage a monster takes in the Chilling Areas of Algor Mortis's wearers. It is the
    /// same modifier from each of them, so only the strongest counts.</summary>
    static int ChillingAreaLightningTaken(SpawnedMonster monster, double now)
    {
        if (!AnyChillingAreaLightning || monster.ActiveArea is not { } area || !ChillingAreaLightning.TryGetValue(area, out var players) || players.Count == 0
            || monster is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null }) return 0;
        int taken = 0;
        foreach (var (player, pct) in players)
            if (pct > taken && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
                && InOwnedChillingArea(player, monster, double.IsNaN(now) ? AreaTime(player) : now))
                taken = pct;
        return taken;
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
            if (player.Area.Monsters.TryGetValue(id, out var blindTarget))
                RecordAreaBlind(player, blindTarget, player.BlindAura, blinded, now);
            if (blinded) player.Area.Buffs.Set(id, new(FlaskGrounds.BlindedBuffRow, player.Id, Tag: (ushort)BuffTag.BlindAura));
            else player.Area.Buffs.Clear(id, FlaskGrounds.BlindedBuffRow, player.Id, tag: (ushort)BuffTag.BlindAura);
            counts[blinded ? 0 : 1]++;
        }
        // Physical Aegis blinds nearby enemies only while any capacity remains. It has its own instances, so depleting the
        // Aegis removes only this source and leaves a timed hit Blind untouched.
        var aegis = PhysicalAegisStatus(player, now);
        foreach (var (id, _, blinded) in aegis.Blind.Reconcile(Inside(AegisBlindZone), player.Area.Monsters.ContainsKey, () => 1))
        {
            if (player.Area.Monsters.TryGetValue(id, out var blindTarget))
                RecordAreaBlind(player, blindTarget, aegis.Blind, blinded, now);
            if (blinded) player.Area.Buffs.Set(id, new(FlaskGrounds.BlindedBuffRow, player.Id, Tag: (ushort)BuffTag.AegisBlind));
            else player.Area.Buffs.Clear(id, FlaskGrounds.BlindedBuffRow, player.Id, tag: (ushort)BuffTag.AegisBlind);
            counts[blinded ? 0 : 1]++;
        }
    }
}

using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modding;

/// <summary>
/// Bino's Kitchen Knife's regeneration (BuffDefinitions <c>life_regen_from_spread_poison</c>): 400 Life per second while
/// the spread poison lasts. Timed and presented like <see cref="KillOnslaught"/>; another player's kill can grant it, so
/// its own lock guards it instead of the owner's Monsters lock.
/// </summary>
public sealed class SpreadPoisonRegeneration
{
    public const ushort BuffRow = 618;
    public const int PerMinute = 400 * 60;
    readonly Lock gate = new();
    double until = double.NegativeInfinity, sentUntil = double.NegativeInfinity;
    ushort buff;
    readonly List<(double From, double Until)> recovery = [];
    double recoveredUntil = double.NegativeInfinity;

    public bool Applied { get { lock (gate) return double.IsFinite(sentUntil); } }
    /// <summary>When the granted regeneration ends.</summary>
    public double Until { get { lock (gate) return until; } }

    /// <summary>A kill at <paramref name="now"/> grants <paramref name="seconds"/>; a shorter grant never shortens it.</summary>
    public bool Grant(double now, double seconds, bool trackRecovery = false)
    {
        lock (gate)
        {
            if (!(seconds > 0) || now + seconds <= until) return false;
            until = now + seconds;
            if (trackRecovery)
            {
                if (recovery.Count > 0 && recovery[^1].Until >= now)
                    recovery[^1] = (recovery[^1].From, until);
                else recovery.Add((now, until));
            }
            return true;
        }
    }

    /// <summary>Recovery earned since this ally's preceding regeneration step, clipped to each grant's lifetime.
    /// Overlapping grants extend the same effect; separated grants preserve the gap.</summary>
    public double Recover(double now)
    {
        lock (gate)
        {
            double seconds = recovery.Sum(w => Math.Max(0, Math.Min(now, w.Until) - Math.Max(recoveredUntil, w.From)));
            recoveredUntil = Math.Max(recoveredUntil, now);
            recovery.RemoveAll(w => w.Until <= now);
            return seconds * PerMinute / 60;
        }
    }

    /// <summary>As <see cref="KillOnslaught.Present"/>: the buff to remove (0 for none), the new buff numbered by
    /// <paramref name="next"/> with its seconds (null for none), whether the stats change. Death ends it.</summary>
    public (ushort Removed, (ushort Buff, double Seconds)? Added, bool Stats)? Present(double now, bool alive, Func<ushort> next)
    {
        lock (gate)
        {
            if (!alive) { until = double.NegativeInfinity; recovery.Clear(); }
            double running = now < until ? until : double.NegativeInfinity;
            bool applied = double.IsFinite(running), was = double.IsFinite(sentUntil);
            bool remove = buff != 0 && !applied;
            bool add = applied && (buff == 0 || running - sentUntil >= 1 || now >= sentUntil);
            if (!remove && !add && applied == was) return null;
            ushort removed = remove || add ? buff : (ushort)0;
            (ushort, double)? added = null;
            if (add) added = (buff = next(), running - now);
            else if (remove) buff = 0;
            sentUntil = running;
            return (removed, added, applied != was);
        }
    }
}

public static partial class Game
{
    /// <summary>"Enemies within 3 metres" (10 cells to the metre).</summary>
    public const int PoisonSpreadRadius = 30;

    /// <summary>Master Toxicist: "Enemies within 1.5 metres" of the dead enemy, measured to each receiver's body (its
    /// <see cref="LivingCollision.Size"/>, the term the melee reach adds), not to its centre.</summary>
    public const int DuringFlaskSpreadRadius = 15;

    static readonly Store<Player, SpreadPoisonRegeneration> SpreadPoisonRegenerations = new();
    static readonly RuleTable<SpawnedMonster, SpreadPoisonRegeneration> AllySpreadPoisonRegenerations = new();
    public static SpreadPoisonRegeneration SpreadPoisonRegenerationOf(Player player) =>
        SpreadPoisonRegenerations.GetValue(player, _ => new());

    // The ordinary monster regeneration step also owns minion and other allied-monster recovery. No second timer.
    static double SpreadPoisonRecovery(SpawnedMonster monster, double now) =>
        AllySpreadPoisonRegenerations.TryGetValue(monster, out var regeneration) ? regeneration.Recover(now) * PanelStats.LifeRegenerationMultiplier(name => monster.Effects[name]) : 0;

    static int SourceStat(Player player, uint name) => StatSourceValues(player).GetValueOrDefault(name);

    /// <summary>The distance from the dead enemy within which <paramref name="receiver"/> is poisoned by Master Toxicist's
    /// spread: 1.5 metres to its body.</summary>
    public static int DuringFlaskSpreadReach(SpawnedMonster receiver) => DuringFlaskSpreadRadius + LivingCollision.Size(receiver);

    /// <summary>GameEvents.Kill: the player killed a poisoned enemy, so its strongest poison stack is applied as a new
    /// poison (<see cref="SpreadPoisonSeconds"/>) to the living enemies around it. Bino's Kitchen Knife reaches every
    /// enemy within 3 metres of it and the player and living allies within 3 metres regenerate Life for that time;
    /// Master Toxicist (while any flask effect runs) reaches the enemies within 1.5 metres of their own body. One spread
    /// per kill, in the union of the active sources' reach. A spread poison can spread again from its own kill.</summary>
    public static void SpreadPoisonOnKill(KillContext kill)
    {
        var player = kill.Player;
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !kill.PlayerKill || player.PlayerLife == 0) return;
        double now = ProjectileWorldTime(player);
        if (kill.Monster.Poisons.StacksAtDeath(now) == 0) return;
        var sources = StatSourceValues(player);
        bool bino = sources.GetValueOrDefault(Stat.UniqueSpreadPoisonToNearbyEnemiesOnKill) > 0;
        bool masterToxicist = !ChestExplosions.TryGetValue(kill.Monster, out _)
            && sources.GetValueOrDefault(Stat.UniqueSpreadPoisonToNearbyEnemiesDuringFlaskEffect) > 0
            && AnyFlaskEffect(player);
        if (!bino && !masterToxicist) return;
        bool regenerates = bino && sources.GetValueOrDefault(Stat.UniqueSpreadPoisonToNearbyAlliesAs200LifeRegenerationPerSecondOnKill) > 0;
        SpreadPoisonFromKill(player, kill.Monster, kill.At, now,
            bino, regenerates, name => sources.GetValueOrDefault(name), playerInflicted: true, masterToxicist, sources);
    }

    static bool CanCreditSpread(Player? player, GameArea area) =>
        CurrentGameWork
        && player is
        {
            Closed: false, LeavingArea: false, Connection.PlayerSent: true,
            Connection.WorldOutput.Closed: false, PlayerLife: > 0,
        }
        && ReferenceEquals(player.Area, area)
        && !HardcoreProgressBlocked(player);

    static Player? ResolveProxyFloorOwner(Player runner, GameArea area, uint targetId,
        (int X, int Y) at, double now, Player? source)
    {
        var proxyOwner = source is
        {
            Closed: false, LeavingArea: false, Connection.PlayerSent: true, Connection.WorldOutput.Closed: false,
        } liveProxy && ReferenceEquals(liveProxy.Area, area) ? liveProxy : null;
        if (proxyOwner is not null)
            return GravebindCreditsKill(proxyOwner, at, now) && !HardcoreProgressBlocked(proxyOwner)
                ? proxyOwner : GravebindRecipientInArea(proxyOwner, targetId, at, now, excludePlayerId: proxyOwner.Id);
        return GravebindRecipientInArea(runner, targetId, at, now, excludePlayerId: 0);
    }

    /// <summary>Spreads poison (Bino's Kitchen Knife / Master Toxicist) when a monster hits a non-lethal life floor
    /// (such as a Legion stasis breakout), clears the broken target's remaining poison and leech reflection DoTs so it
    /// cannot tick to death while held, and defers the spread onto the next area frame via <see cref="GameArea.Defer"/>
    /// so <see cref="GameArea.ActivePoisonMonsters"/> is never mutated mid-enumeration. Returns the resolved living
    /// floor-credit player (or <see langword="null"/> for unowned/uncredited damage) so breakout presentation stays
    /// aligned with spread credit. Call inside the area's frame lock.</summary>
    public static Player? SpreadPoisonAtFloorLocked(Player runner, SpawnedMonster target)
    {
        var area = runner.Area;
        var floorSource = currentFloorDamageSource;
        // Prefer the damaging attacker's clock so co-op breakouts never lag behind a same-tick poison.
        var clockPlayer = floorSource.Source is
        {
            Closed: false, LeavingArea: false, Connection.PlayerSent: true, Connection.WorldOutput.Closed: false,
        } activeSource && ReferenceEquals(activeSource.Area, area) ? activeSource : runner;
        double now = Math.Max(ProjectileWorldTime(clockPlayer), AreaTime(clockPlayer));
        var at = target.Walk.Position(now);
        bool poisonFloor = floorSource.Kind == FloorDamageKind.PoisonDot;
        if (poisonFloor) target.Poisons.RememberDeath(now, poisonDeath: true);
        var strongest = target.Poisons.StrongestWithCredit(now);

        Player? owner = null;
        switch (floorSource.Kind)
        {
            case FloorDamageKind.PoisonDot:
                if (strongest is var (_, _, poisonOwner))
                    owner = poisonOwner is not null ? DotOwner(runner, poisonOwner) : null;
                break;
            case FloorDamageKind.Direct:
                owner = floorSource.Source is
                {
                    Closed: false, LeavingArea: false, Connection.PlayerSent: true,
                    Connection.WorldOutput.Closed: false,
                } direct && ReferenceEquals(direct.Area, area) ? direct : null;
                break;
            case FloorDamageKind.Proxy:
                owner = ResolveProxyFloorOwner(runner, area, target.ObjectId, at, now, floorSource.Source);
                break;
        }

        if (!target.Poisons.Idle || target.Poisons.HasDeathSnapshot)
        {
            target.Poisons.Clear();
            EndDot(runner, target.ObjectId, ref target.Poisons.Buff, target.Poisons.BuffSource);
        }
        if (LeechReflectionDots.TryGetValue(target, out var reflected)) reflected.Clear();

        var credit = CanCreditSpread(owner, area) ? owner : null;
        if (credit is null || strongest is not var (spreadDps, _, _)) return credit;

        bool bino, masterToxicist, regenerates;
        Dictionary<uint, int> sourcesSnapshot;
        Dictionary<uint, int>? chillSnapshot;
        // Co-op DoT ticks may acquire two same-area players' Gates in either order across frames; deadlock is prevented
        // because all same-area frames run serially on one AreaFrames driver thread and off-frame callers never nest a
        // second player's Gate. Locking credit.Gate here captures exact floor-time gear/flask state for every caller.
        lock (LevelUpdatesFor(credit).Gate)
        {
            if (!CanCreditSpread(credit, area)) return null;
            var liveSources = StatSourceValues(credit);
            bino = liveSources.GetValueOrDefault(Stat.UniqueSpreadPoisonToNearbyEnemiesOnKill) > 0;
            masterToxicist = liveSources.GetValueOrDefault(Stat.UniqueSpreadPoisonToNearbyEnemiesDuringFlaskEffect) > 0
                && AnyFlaskEffect(credit, liveSources);
            if (!bino && !masterToxicist) return credit;
            regenerates = bino && liveSources.GetValueOrDefault(
                Stat.UniqueSpreadPoisonToNearbyAlliesAs200LifeRegenerationPerSecondOnKill) > 0;
            sourcesSnapshot = new Dictionary<uint, int>(liveSources);
            chillSnapshot = sourcesSnapshot.GetValueOrDefault(Stat.NonChilledEnemiesYouPoisonAreChilled) != 0
                ? new Dictionary<uint, int>(PlayerStatValues(credit)) : null;
        }

        // Snapshot eligible targetable receivers at floor time so a same-tick ReleaseArmy waking the broken member
        // (and previously broken shells) into fresh SpawnedMonster bodies cannot be poisoned by this deferred spread.
        int radius = bino || regenerates ? PoisonSpreadRadius : DuringFlaskSpreadRadius;
        List<(uint Id, SpawnedMonster Monster)>? receivers = null;
        foreach (var (mid, m) in area.MonstersNear(at, radius, now))
        {
            if (ReferenceEquals(m, target) || m.Dead || m.Life == 0 || !m.Hostile || m.Invulnerable
                || m.EntranceGrace || m.ScriptHeld || m.NonTargetable || m.ProjectileUntargetable) continue;
            int reach = Math.Max(bino ? PoisonSpreadRadius : 0, masterToxicist ? DuringFlaskSpreadReach(m) : 0);
            if (Dist(m.Walk.Position(now), at) > reach) continue;
            (receivers ??= []).Add((mid, m));
        }
        if (receivers is null && !regenerates) return credit;
        IReadOnlyList<(uint Id, SpawnedMonster Monster)> receiverSnapshot = receivers is not null ? receivers : [];

        area.Defer(world =>
        {
            if (!CanCreditSpread(credit, world)) return;
            lock (LevelUpdatesFor(credit).Gate)
            {
                if (!CanCreditSpread(credit, world)) return;
                world.AssertOwner();
                if (ChargeSessions.TryGetValue(credit, out var charges))
                    charges.SettleDegeneration(ResourceEffectsTime(credit));
                SpreadPoisonFromKill(credit, target, at, Math.Max(ProjectileWorldTime(credit), AreaTime(credit)),
                    bino, regenerates, name => sourcesSnapshot.GetValueOrDefault(name),
                    playerInflicted: true, masterToxicist, sourcesSnapshot, dpsOverride: spreadDps,
                    chillStatsOverride: chillSnapshot, receiversOverride: receiverSnapshot);
            }
        });
        return credit;
    }

    static void ClearMonsterPoisonOnAreaFrame(GameArea area, uint id, SpawnedMonster monster)
    {
        if (!area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, monster)) return;
        if (!monster.Poisons.Idle || monster.Poisons.HasDeathSnapshot)
        {
            monster.Poisons.Clear();
            if (monster.Poisons.Buff is ushort shown) area.Buffs.Clear(id, shown, monster.Poisons.BuffSource);
            monster.Poisons.Buff = null;
            area.ActivePoisonMonsters.Remove(id);
        }
        if (LeechReflectionDots.TryGetValue(monster, out var reflected))
        {
            reflected.Clear();
            area.ActiveLeechReflectionMonsters.Remove(id);
        }
    }

    /// <summary>Clears active poisons and poison buffs on monsters broken out by non-floor paths (e.g. Legion war
    /// chest explosion, early end, or module unload) so lingering poison ticks cannot kill stasis shells after
    /// <c>OnNonLethalZero</c> is cleared. Runs synchronously when the area frame is owned (or undriven in tests),
    /// otherwise defers onto <paramref name="area"/> so <see cref="MonsterPoisons"/> is never inspected off-frame
    /// and a single player leaving mid-await cannot skip cleanup.</summary>
    public static void ClearMonstersPoisonOnBreakout(GameArea area,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)> targets)
    {
        if (targets.Count == 0) return;
        if (!area.Driven || area.Owned)
        {
            for (int i = 0; i < targets.Count; i++)
                ClearMonsterPoisonOnAreaFrame(area, targets[i].Id, targets[i].Monster);
            return;
        }
        var snapshot = new (uint Id, SpawnedMonster Monster)[targets.Count];
        for (int i = 0; i < targets.Count; i++) snapshot[i] = targets[i];
        area.Defer(world =>
        {
            for (int i = 0; i < snapshot.Length; i++)
                ClearMonsterPoisonOnAreaFrame(world, snapshot[i].Id, snapshot[i].Monster);
        });
    }

    /// <summary>Single-monster overload of <see cref="ClearMonstersPoisonOnBreakout"/>.</summary>
    public static void ClearMonsterPoisonOnBreakout(GameArea area, uint id, SpawnedMonster monster)
    {
        if (!area.Driven || area.Owned)
        {
            ClearMonsterPoisonOnAreaFrame(area, id, monster);
            return;
        }
        area.Defer(world => ClearMonsterPoisonOnAreaFrame(world, id, monster));
    }

    static void SpreadPoisonFromKill(Player player, SpawnedMonster dead, (int X, int Y) at, double now,
        bool bino, bool regenerates, Func<uint, int> stats, bool playerInflicted, bool masterToxicist = false,
        IReadOnlyDictionary<uint, int>? sources = null, KillLootSupport loot = default, double? dpsOverride = null,
        IReadOnlyDictionary<uint, int>? chillStatsOverride = null,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)>? receiversOverride = null)
    {
        double dps;
        if (dpsOverride is { } captured) dps = captured;
        else if (dead.Poisons.Strongest(now) is var (strongestDps, _)) dps = strongestDps;
        else return;
        double seconds = SpreadPoisonSeconds(stats);
        int spread = 0;
        IReadOnlyDictionary<uint, int>? chillPlayerStats = chillStatsOverride;
        void TryPoisonReceiver(uint mid, SpawnedMonster m)
        {
            if (CannotBePoisoned(m.Effects)) return;
            int avoid = AvoidPoisonPct(m.Effects);
            if (avoid > 0 && RandomRolls.Chance(avoid, 100, AreaRng(player))) return;
            double lasts = seconds * MonsterPoisons.SelfDuration(name => m.Effects[name]);
            if (m.Poisons.Add(now, dps, lasts, loot, player, preventsLifeRegeneration:
                stats(Stat.EnemiesPoisonedByYouCannotRegenLife) != 0, sourceIsPlayer: playerInflicted))
            {
                player.Area.ActivePoisonMonsters.Add(mid);
                if (playerInflicted) InflictedLocked(player, m, AilmentType.Poison, now + lasts / m.RecipientDebuffRate,
                    countAsInflicted: true, playerStats: sources, appliedAt: now);
                if (stats(Stat.NonChilledEnemiesYouPoisonAreChilled) != 0)
                {
                    var chillStats = chillPlayerStats ??= PlayerStatValues(player);
                    ApplyIcefangChillLocked(player, m, now, chillStats.GetValueOrDefault, chillStats, recoverOnNewChill: true);
                }
                ShowPoisonBuff(player, mid, m, PoisonBuffToShow(player, m, now));
                spread++;
            }
        }
        if (receiversOverride is not null)
        {
            for (int i = 0; i < receiversOverride.Count; i++)
            {
                var (mid, m) = receiversOverride[i];
                if (!player.Area.Monsters.TryGetValue(mid, out var current) || !ReferenceEquals(current, m)) continue;
                if (ReferenceEquals(m, dead) || m.Dead || m.Life == 0 || !m.Hostile || m.Invulnerable
                    || m.EntranceGrace || m.ScriptHeld || m.NonTargetable || m.ProjectileUntargetable) continue;
                TryPoisonReceiver(mid, m);
            }
        }
        else
        {
            // The grid includes the receiver's body. Keep the precise centre/edge test below for each source.
            int radius = bino || regenerates ? PoisonSpreadRadius : DuringFlaskSpreadRadius;
            foreach (var (mid, m) in player.Area.MonstersNear(at, radius, now))
            {
                if (ReferenceEquals(m, dead) || m.Dead || m.Life == 0 || !m.Hostile || m.Invulnerable
                    || m.EntranceGrace || m.ScriptHeld || m.NonTargetable || m.ProjectileUntargetable) continue;
                int reach = Math.Max(bino ? PoisonSpreadRadius : 0, masterToxicist ? DuringFlaskSpreadReach(m) : 0);
                if (Dist(m.Walk.Position(now), at) > reach) continue;
                TryPoisonReceiver(mid, m);
            }
        }
        if (playerInflicted && spread > 0) ReservationPoisonLocked(player, now);
        if (regenerates)
        {
            foreach (var (_, ally) in player.Area.MonstersNear(at, PoisonSpreadRadius, now))
                if (ally is { Hostile: false, Dead: false, Life: > 0 }
                    && Dist(ally.Walk.Position(now), at) <= PoisonSpreadRadius)
                    AllySpreadPoisonRegenerations.GetValue(ally, _ => new()).Grant(now, seconds, trackRecovery: true);
            if (player.PlayerLife > 0 && Dist(player.Walk.Position(AreaTime(player)), at) <= PoisonSpreadRadius)
                SpreadPoisonRegenerationOf(player).Grant(AreaTime(player), seconds);
        }
        PresentStats(player);
        if (ServerTrace.Skills) Console.WriteLine($"[gateway] poison spread to {spread} enemies ({dps:0} dps, {seconds:0.0} s)");
        if (!regenerates) return;
        // Another player's grant is theirs, on their clock; their Stats phase presents it.
        foreach (var peer in player.Instance?.Presence.PlayersExcept(player.Id) ?? [])
            if (peer is
                {
                    Closed: false, LeavingArea: false, Connection.WorldOutput.Closed: false, PlayerLife: > 0,
                } other
                && ReferenceEquals(other.Area, player.Area)
                && !HardcoreProgressBlocked(other)
                && Dist(other.Walk.Position(AreaTime(other)), at) <= PoisonSpreadRadius
                && SpreadPoisonRegenerationOf(other).Grant(AreaTime(other), seconds)
                && Logged(true, () => PresentStats(other)))
                Console.WriteLine($"[gateway] Bino's: regeneration granted to player 0x{peer.Id:x} for {seconds:0.0} s");
    }

    /// <summary>The spread starts a fresh default-duration poison, with global duration modifiers. Its copied DPS
    /// already includes faster-poison modifiers; applying those a second time would shorten the new poison twice.</summary>
    public static double SpreadPoisonSeconds(Func<uint, int> get) => MonsterPoisons.BaseSeconds(get);

    /// <summary>The regeneration's Life per minute while it applies (CharacterStatSources).</summary>
    static Dictionary<uint, int> WithSpreadPoisonRegeneration(Player player, Dictionary<uint, int> sources)
    {
        if (player.PlayerLife == 0 || !SpreadPoisonRegenerationOf(player).Applied || !(Stat.BaseLifeRegenerationRatePerMinute is var key))
            return sources;
        var result = new Dictionary<uint, int>(sources);
        result[key] = result.GetValueOrDefault(key) + SpreadPoisonRegeneration.PerMinute;
        return result;
    }

    public static byte[]? SpreadPoisonRegenerationPresentation(Player player)
    {
        if (player.Closed || player.LeavingArea || player.RageRetired) return null;
        double now = ProjectileWorldTime(player), clock = AreaTime(player);
        foreach (var (_, monster) in player.Area.Monsters)
            if (AllySpreadPoisonRegenerations.TryGetValue(monster, out var ally) && ally.Until > now)
                PresentIn(player, ally.Until - now);
        if (SpreadPoisonRegenerationOf(player).Until > clock) PresentIn(player, SpreadPoisonRegenerationOf(player).Until - clock);
        bool allyChanged = false;
        foreach (var (id, monster) in player.Area.Monsters)
            if (AllySpreadPoisonRegenerations.TryGetValue(monster, out var ally)
                && ally.Present(now, !monster.Dead && monster.Life > 0, () => player.NextBuff++) is var (gone, fresh, _))
            {
                if (fresh is var (_, duration))
                {
                    player.Area.Buffs.Set(id, new(SpreadPoisonRegeneration.BuffRow, player.Id, U68: Buff.Seconds(duration)));
                    allyChanged = true;
                }
                else if (gone != 0)
                {
                    player.Area.Buffs.Clear(id, SpreadPoisonRegeneration.BuffRow, player.Id);
                    allyChanged = true;
                }
            }
        var regeneration = SpreadPoisonRegenerationOf(player);
        if (regeneration.Present(AreaTime(player), player.PlayerLife > 0, () => player.NextBuff++)
            is not var (removed, added, stats)) return allyChanged ? [] : null;
        var bytes = new List<byte>();
        if (added is var (_, seconds))
            player.Area.Buffs.Set(player.Id, new(SpreadPoisonRegeneration.BuffRow, player.Id, U68: Buff.Seconds(seconds)));
        else if (removed != 0) player.Area.Buffs.Clear(player.Id, SpreadPoisonRegeneration.BuffRow, player.Id);
        if (stats)
        {
            MarkPlayerStats(player, PlayerStatStep.Sources);
            RecomputePoolsAndSpeed(player);
            bytes.AddRange(PlayerStatsOffFrames(player));
            Console.WriteLine($"[gateway] Bino's regeneration {(added is var (_, s) ? $"started, {s:0.0} s" : "ended")}");
        }
        return [.. bytes];
    }

    public static Task SendSpreadPoisonRegeneration(Player player) =>
        Send(player, [], null, atGate: () => SpreadPoisonRegenerationPresentation(player));
}

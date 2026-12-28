using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>Final Gasp on Nightmare maps (stat <c>map_rare_monsters_have_final_gasp</c>, "Rare monsters in area Temporarily
/// Revive on death"). Client data: monster mod 33251 FromMapModFinalGasp (stat 7563 retaliation_godmode_ghost_duration_ms
/// 5000, 1940 corpse_cannot_be_destroyed, 1941 cannot_be_dominated), buff 1053 godmode_ghost (damage immune, cannot die, hidden
/// monster), daemon variety 6705 GodmodeGhostNovaDaemon with GrantedEffects 2797 GodmodeGhostProjectileBlack (8 projectiles,
/// cast 1200 ms, cooldown 1500 ms).
/// A rare spawned in such a map is armed (<see cref="SpawnedMonster.OnFirstLethal"/>, with its own area and instance kept at
/// spawn): the first lethal hit of any kind leaves it at 1 life, damage-immune and held, with buff 1053 for the window. The
/// area tick (monster runner) casts the nova every 1.5 s and, at the deadline, kills it through the same kill commit a lethal
/// hit reaches (<see cref="Game.CaptureLethalStateLocked"/>, then life 0 and MonsterKilled), once, credited to the last hitter.
/// Every other exit (no runner, area end, unload) releases the ghost, so the next hit kills it normally.
/// Nothing here runs on a hit except the one null check in <c>TakeDamageLocked</c> (and, on an immune monster, the check
/// that keeps the killer to the call that started the window).
/// ESTIMATED: the buff's own stats (the client table gives none), the AI cadence beyond the 1.5 s cooldown, the nova's reach
/// and the width of a projectile (the ghost's skill is drawn by the client, the hit is the server's).</summary>
public static class MapFinalGasp
{
    /// <summary>BuffDefinitions 1053 godmode_ghost.</summary>
    public const ushort GhostBuffRow = 1053;
    /// <summary>The window, seconds: mod 33251's retaliation_godmode_ghost_duration_ms (5000).</summary>
    public const double WindowSeconds = 5;
    // GE 2797: cooldown 1500 ms, cast 1200 ms.
    const double NovaCycle = 1.5, NovaCast = 1.2;

    sealed class State(GameArea area, InstanceState? instance, uint id)
    {
        public readonly GameArea Area = area;
        public readonly InstanceState? Instance = instance;
        public readonly uint Id = id;
        public bool Ghost, ByMinion, Fresh;
        public double Deadline, NextNova;
        public uint KillerId;
        public MapStrongboxes.GhostNovaCast? Cast;
    }

    // Every armed rare and every ghost, by monster; the ghosts of an area also sit in a short list the tick walks.
    static readonly RuleTable<SpawnedMonster, State> States = new();
    static readonly RuleTable<GameArea, List<SpawnedMonster>> Ghosts = new();

    /// <summary>Whether a rare spawned for this player's map carries Final Gasp. Decided once at spawn.</summary>
    public static bool Applies(Player player, MonsterRarity rarity, bool friendly, bool scripted) =>
        rarity == MonsterRarity.Rare && !friendly && !scripted
        && MapModsOf(player)?.Get(Stat.MapRareMonstersHaveFinalGasp) > 0;

    /// <summary>Whether a hostile monster carries Final Gasp of its own: the rare monster modifier MonsterModFinalGasp
    /// (retaliation_godmode_ghost_duration_ms 5000, as the map's mod 33251). Decided once at spawn.</summary>
    public static bool Carries(MonsterModSet? mods, bool friendly) =>
        !friendly && mods?.Effects[Stat.RetaliationGodmodeGhostDurationMs] > 0;

    /// <summary>Arms the rare (before it is added to the area): its first lethal hit starts the ghost window. The area and
    /// instance are the rare's own, taken now.</summary>
    public static void Arm(Player player, uint id, SpawnedMonster monster)
    {
        States.AddOrUpdate(monster, new State(player.Area, player.Instance, id));
        monster.OnFirstLethal = Begin;
    }

    // Taken once when the player enters (GameEvents.AreaTickWork), and a rare with the monster modifier can stand in any
    // area: every area ticks, and Tick returns at once where no ghost stands.
    public static Func<Player, double, Task>? ForArea(Player player) => Tick;

    public static async Task Leaving(Player player)
    {
        if (!Ghosts.TryGetValue(player.Area, out var list)) return;
        lock (list) if (list.Count == 0) return;
        if (player.Instance?.PlayersExcept(player.Id).Any(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, player.Area)) == true)
            return;
        SpawnedMonster[] all;
        lock (list) all = [.. list];
        foreach (var m in all)
        {
            if (!States.TryGetValue(m, out var s)) continue;
            // The leaving player is still in the area: they take the pending nova's daemon away.
            if (s.Cast is { } pending) { s.Cast = null; await MapStrongboxes.FinishGhostNova(player, pending, hit: false); }
            Release(m, s);
        }
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (m, s) in States.ToArray())
            {
                m.OnFirstLethal = null;
                if (!s.Ghost) continue;
                // Off the area's frame the release waits for it, as the sibling clean-ups do.
                if (s.Area.Driven && !s.Area.Owned) s.Area.Defer(_ => Stop(m, s));
                else Stop(m, s);
            }
        }
    }

    // The rare whose window the damage call running on this thread has just started: Begin runs inside that call
    // (TakeDamageLocked), and the caller's owner and minion marks follow at once under the same lock. A later call on the
    // ghost (immune, so it also returns 1 life) clears it first (Settled), so only the starting call names the killer.
    [ThreadStatic] static SpawnedMonster? starting;

    /// <summary>A damage call reached the ghost after its window began (TakeDamageLocked's immune branch): it is not the
    /// one that started it.</summary>
    internal static void Settled(SpawnedMonster m)
    {
        if (ReferenceEquals(starting, m)) starting = null;
    }

    /// <summary>The owner whose damage (a DoT, an aura, a minion's fire) started the ghost: credited with its death.</summary>
    internal static void NoteOwner(Player owner, SpawnedMonster m)
    {
        if (ReferenceEquals(starting, m) && States.TryGetValue(m, out var s) && s.Fresh && ReferenceEquals(owner.Area, s.Area))
            s.KillerId = owner.Id;
    }

    /// <summary>A minion's, totem's or trap's lethal hit (<c>OwnedKillLocked</c> with 1 life left) is the one that started the
    /// window: the real death is then not the player's own hit.</summary>
    internal static void MarkOwned(SpawnedMonster m)
    {
        if (ReferenceEquals(starting, m) && States.TryGetValue(m, out var s) && s.Fresh) { s.ByMinion = true; s.Fresh = false; }
    }

    // In the area's frame, under the hit's lock: the monster is at 1 life already.
    static void Begin(SpawnedMonster m)
    {
        if (!States.TryGetValue(m, out var s)) return;
        var area = s.Area;
        double now = area.Time;
        s.KillerId = m.LastHitBy is { Closed: false, LeavingArea: false } by && ReferenceEquals(by.Area, area) ? by.Id : 0;
        s.ByMinion = false;
        s.Fresh = true;
        starting = m;
        s.Ghost = true;
        s.Deadline = now + WindowSeconds;
        s.NextNova = now;
        m.DamageImmune = true;
        NotifyConduitTargetChanged(m, now);
        var at = m.Walk.Position(now);
        m.Walk.Order(at.X, at.Y, now);
        m.LastTarget = null;
        m.BusyUntil = double.PositiveInfinity;
        m.ActionGeneration++;
        area.Buffs.Set(s.Id, new Buff(GhostBuffRow, s.KillerId != 0 ? s.KillerId : s.Id, U68: Buff.Seconds(WindowSeconds)));
        var list = Ghosts.GetValue(area, _ => []);
        lock (list) list.Add(m);
        Console.WriteLine($"[map-content] final gasp: {m.Label} 0x{s.Id:x} becomes a ghost for {WindowSeconds:0.#} s");
    }

    // A ghost that ends with the module or the area: its pending nova's daemon goes (off the clients too), then the release.
    static void Stop(SpawnedMonster m, State s)
    {
        if (s.Cast is { } c)
        {
            s.Cast = null;
            MapStrongboxes.DropDaemon(s.Area, s.Instance, c.Shown, c.Daemon, "Final Gasp nova, module unloaded");
        }
        Release(m, s);
    }

    // The ghost ends without its death: the next hit kills it like any monster. Sync, safe from any thread of the frame.
    static void Release(SpawnedMonster m, State s, bool log = true)
    {
        if (!s.Ghost) return;
        s.Ghost = false;
        Settled(m);
        m.DamageImmune = false;
        m.BusyUntil = s.Area.Time;
        s.Area.Buffs.ClearRow(s.Id, GhostBuffRow);
        if (Ghosts.TryGetValue(s.Area, out var list)) lock (list) list.Remove(m);
        States.Remove(m);
        if (log) Console.WriteLine($"[map-content] final gasp: {m.Label} 0x{s.Id:x} released without dying");
    }

    static async Task Tick(Player player, double seconds)
    {
        var area = player.Area;
        if (!Ghosts.TryGetValue(area, out var list)) return;
        if (!IsMonsterRunner(player) || player.Paused || player.Closed || player.LeavingArea) return;
        SpawnedMonster[] ghosts;
        lock (list) { if (list.Count == 0) return; ghosts = [.. list]; }
        double now = area.Time;
        foreach (var m in ghosts)
        {
            if (!States.TryGetValue(m, out var s) || !s.Ghost) { lock (list) list.Remove(m); continue; }
            s.Fresh = false;
            if (m.Dead || !ReferenceEquals(area.Monsters.GetValueOrDefault(s.Id), m))
            {
                if (s.Cast is { } stale) { s.Cast = null; await MapStrongboxes.FinishGhostNova(player, stale, hit: false); }
                Release(m, s);
                continue;
            }
            if (s.Cast is { } cast && now >= cast.HitAt)
            {
                s.Cast = null;
                await MapStrongboxes.FinishGhostNova(player, cast, hit: true);
                if (!s.Ghost) continue;
            }
            if (now >= s.Deadline) { await Die(player, m, s); continue; }
            if (s.Cast is null && now >= s.NextNova && now + NovaCast <= s.Deadline)
            {
                s.NextNova = now + NovaCycle;
                var begun = await MapStrongboxes.BeginGhostNova(player, m.Walk.Position(now), now);
                // Released while the daemon was being shown (a leaving player, the area's end): take it away at once.
                if (begun is not null && (!s.Ghost || !ReferenceEquals(player.Area, area)))
                    await MapStrongboxes.FinishGhostNova(player, begun, hit: false);
                else s.Cast = begun;
            }
        }
    }

    // The real death: the same commit a lethal hit reaches (lethal state captured, life 0, MonsterKilled), once.
    static async Task Die(Player runner, SpawnedMonster m, State s)
    {
        var area = s.Area;
        if (s.Cast is { } pending) { s.Cast = null; await MapStrongboxes.FinishGhostNova(runner, pending, hit: false); }
        var killer = runner;
        if (s.KillerId != 0 && s.KillerId != runner.Id)
            foreach (var p in runner.Instance?.PlayersExcept(0) ?? [])
                if (p.Id == s.KillerId && !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, area)) { killer = p; break; }
        using (ProjectileMutation(killer))
        {
            if (!CurrentGameWork || m.Dead || area.Monsters.GetValueOrDefault(s.Id) != m) { Release(m, s); return; }
            // Protected from dying since the window began (a mod's CannotDie): the ghost ends without its death.
            if (m.CannotDie) { Release(m, s); return; }
            Release(m, s, log: false);
            if (s.ByMinion) OwnedKillLocked(m, 0);
            CaptureLethalStateLocked(killer, m);
            m.Life = 0;
            m.Aggro = false;
            m.Dead = true;
            m.ActionGeneration++;
            CleanupDeadMonsterLocked(area, s.Id, m);
            CollectVaalSoulAtDeathLocked(killer, m);
        }
        SetStats(killer, s.Id, [(Stat.HideMiniLifeBar, 1)]);
        await SendWorldRecord(killer, s.Id, InstanceProtocol.LifeUpdate(s.Id, 0), $"0x01b1 monster 0x{s.Id:x} ({m.Label}) final gasp ends");
        await MonsterKilled(killer, s.Id, m, byMinion: s.ByMinion, byHit: false, skillStats: null, meleeKill: false);
    }
}

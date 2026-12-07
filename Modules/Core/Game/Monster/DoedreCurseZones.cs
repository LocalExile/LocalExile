using GameServer.Core;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Erythrophagia's (<c>Doedre/DoedreMapBoss2</c>, Phantasmagoria Map) three fixed curse zones: Vulnerability, Temporal
/// Chains and Enfeeble, overlapping around the arena middle. Each is a hidden <c>Daemon/CurseZoneDaemon*</c> in the
/// client, whose aura mod (<c>DoedreCurseZoneAura*</c>, BuffTemplates <c>AuraRadius</c> 52) curses whoever stands in
/// it; the server holds that curse on the players inside and draws the zone with its
/// <c>monsters_effects/aura/curse_aura_zone</c> ring. The zones' placement comes from the boss's server-side AI, which
/// the client lacks: they are laid out as observed in the live game, three circles sharing the arena middle.
/// </summary>
public static class DoedreCurseZones
{
    const string ArenaMiddle = "Metadata/Monsters/Maligaro/MaligaroArenaMiddle";
    const string ArtRoot = "Metadata/Effects/Spells/monsters_effects/aura/curse_aura_zone/";

    // The ring meshes' BoundingBox half-extent (vulnerabilityzone.sm and its siblings): 638.421 world units.
    const double ArtWorldRadius = 638.421;
    const double WorldPerCell = 250d / 23;
    // The arena middle is shared by the three circles; their centres stand this fraction of a radius from it.
    const double CentreOffset = 0.58;
    // A player approaching the arena sees the zones before the boss wakes.
    const double ShowRange = 130;
    const double CheckInterval = 0.35;

    static readonly string[] Bosses =
    [
        "Metadata/Monsters/Doedre/DoedreMapBoss2",
        "Metadata/Monsters/Doedre/DoedreMapBoss2Standalone",
        "Metadata/Monsters/Doedre/DoedreMapBoss2Elder",
    ];

    /// <summary>One zone: the client's daemon, its ring and the curse flag the held debuff carries.</summary>
    static readonly (string Daemon, string Art, uint Flag, double Angle)[] Kinds =
    [
        ("Metadata/Monsters/Daemon/CurseZoneDaemonEnfeeble", "enfeeble.ao", Stat.YouAreCursedWithEnfeeble, -Math.PI / 2 - Math.Tau / 3),
        ("Metadata/Monsters/Daemon/CurseZoneDaemonTemporalChains", "temporal_chains.ao", Stat.YouAreCursedWithTemporalChains, -Math.PI / 2 + Math.Tau / 3),
        ("Metadata/Monsters/Daemon/CurseZoneDaemonVulnerability", "vulnerability.ao", Stat.YouAreCursedWithVulnerability, -Math.PI / 2),
    ];

    sealed record Zone(ushort BuffRow, int Radius, IReadOnlyDictionary<uint, int> Stats, string Art, double Angle);

    static IReadOnlyList<Zone>? zones;
    static HashSet<string>? areas;

    /// <summary>The zones as the client tables define them, read once; empty when a row is missing.</summary>
    static IReadOnlyList<Zone> Zones => zones ??= ReadZones();

    static IReadOnlyList<Zone> ReadZones()
    {
        var varieties = ClientTables.TableOrEmpty("MonsterVarieties");
        var mods = ClientTables.TableOrNull("Mods");
        var templates = ClientTables.TableOrNull("BuffTemplates");
        if (mods is null || templates is null) return [];
        List<Zone> list = [];
        foreach (var kind in Kinds)
        {
            var daemon = varieties.Where(r => r.TextOrNull("Id") == kind.Daemon).Take(1).ToArray();
            if (daemon.Length == 0) return [];
            var auras = daemon[0].Ints("ModsKeys").Select(m => mods[m]).Where(m => m.IntOrNull("BuffTemplate1") is not null).Take(1).ToArray();
            if (auras.Length == 0 || auras[0].IntOrNull("BuffTemplate1") is not int templateRow) return [];
            var aura = auras[0];
            var template = templates[templateRow];
            Dictionary<uint, int> stats = new() { [kind.Flag] = 1 };
            for (int i = 1; i <= 6; i++)
                if (aura.IntOrNull($"StatsKey{i}") is int statRow && statRow >= 0 && (uint)statRow + 1 != Stat.CurseCount
                    && aura.IntOrNull($"Stat{i}Min") is int value and not 0)
                    stats[(uint)statRow + 1] = value;
            list.Add(new((ushort)template.Int("BuffDefinitionsKey"), template.Int("AuraRadius"), stats, ArtRoot + kind.Art, kind.Angle));
        }
        return list;
    }

    /// <summary>The areas Erythrophagia is the boss of (WorldAreas <c>Bosses_MonsterVarietiesKeys</c>).</summary>
    static HashSet<string> Areas => areas ??= ReadAreas();

    static HashSet<string> ReadAreas()
    {
        var rows = ClientTables.TableOrEmpty("MonsterVarieties").Where(r => Bosses.Contains(r.TextOrNull("Id"))).Select(r => r.Index).ToHashSet();
        return ClientTables.TableOrEmpty("WorldAreas")
            .Where(r => r.Ints("Bosses_MonsterVarietiesKeys").Any(rows.Contains))
            .Select(r => r.Text("Id")!).ToHashSet(StringComparer.Ordinal);
    }

    static readonly RuleTable<InstanceState, State> States = new();

    public static async Task Tick(Player player)
    {
        if (!Areas.Contains(player.Layout.Id) || !CurrentGameWork || !player.Connection.PlayerSent || player.Closed
            || player.LeavingArea || player.Paused || Zones.Count == 0)
            return;
        if (!States.TryGetValue(player.Instance, out var state))
        {
            if (!player.Area.Monsters.Values.Any(m => Bosses.Contains(m.Variety?.Id))) return;
            state = States.GetValue(player.Instance, _ => new State());
        }
        await state.Gate.WaitAsync();
        try
        {
            if (IsMonsterRunner(player))
                await state.Step(player, AreaTime(player));
        }
        finally { state.Exit(); }
    }

    public static async Task Leaving(Player player)
    {
        if (!States.TryGetValue(player.Instance, out var state)) return;
        await state.Gate.WaitAsync();
        try { await state.Release(player); }
        finally { state.Exit(); }
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var pair in States) pair.Value.Stop(pair.Key);
        }
    }

    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly List<TimedEffect> rings = [];
        readonly object[] holders = [new(), new(), new()];
        readonly HashSet<Player> cursed = [];
        (int X, int Y)[]? centres;
        Player? owner;
        InstanceState? stoppedInstance;
        double nextCheck;
        int cleaned;
        bool ended;

        public async Task Step(Player runner, double now)
        {
            if (Volatile.Read(ref stoppedInstance) is not null || ended) return;
            owner = runner;
            // A Twinned map holds two: the zones last while either lives.
            var entry = runner.Area.Monsters.FirstOrDefault(p => Bosses.Contains(p.Value.Variety?.Id) && Alive(p.Value));
            if (entry.Value is not { } boss || !Alive(boss))
            {
                ended = true;
                await End(runner);
                return;
            }

            if (centres is null)
            {
                var players = ActivePlayers(runner);
                var middle = AreaPlacements(runner).Of(ArenaMiddle).FirstOrDefault() is { } p ? (p.X, p.Y) : boss.Walk.Position(now);
                if (!players.Any(pl => pl.PlayerLife > 0 && Distance(pl.Walk.Position(now), middle) <= ShowRange)) return;
                centres = new (int X, int Y)[Zones.Count];
                for (int i = 0; i < Zones.Count; i++)
                {
                    var zone = Zones[i];
                    double offset = zone.Radius * CentreOffset;
                    centres[i] = ((int)Math.Round(middle.Item1 + Math.Cos(zone.Angle) * offset),
                        (int)Math.Round(middle.Item2 + Math.Sin(zone.Angle) * offset));
                    float scale = (float)(zone.Radius * WorldPerCell / ArtWorldRadius);
                    await SpawnTimedEffect(runner, rings, centres[i], zone.Art, double.PositiveInfinity, scale);
                }
                Console.WriteLine($"[gateway] Erythrophagia curse zones at {middle}: {string.Join(", ", centres)}");
            }

            if (now < nextCheck) return;
            nextCheck = now + CheckInterval;
            foreach (var p in ActivePlayers(runner))
            {
                bool any = false;
                var at = p.Walk.Position(now);
                bool able = p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p);
                for (int i = 0; i < Zones.Count; i++)
                {
                    var zone = Zones[i];
                    if (able && Distance(at, centres[i]) <= zone.Radius)
                    {
                        any = true;
                        // Tracked before the await, so a release in between finds every held curse.
                        cursed.Add(p);
                        await HoldPlayerDebuff(p, holders[i], zone.BuffRow, entry.Key, zone.Stats);
                    }
                    else if (cursed.Contains(p))
                        await ReleasePlayerDebuff(p, holders[i]);
                }
                if (any) cursed.Add(p); else cursed.Remove(p);
            }
        }

        async Task End(Player runner)
        {
            foreach (var p in cursed.ToArray())
                await Release(p);
            await ClearAllEffects(runner, rings);
        }

        public async Task Release(Player p)
        {
            if (!cursed.Remove(p)) return;
            foreach (var holder in holders)
                await ReleasePlayerDebuff(p, holder);
        }

        // A hot reload stops the zones: at once when no step runs, else when the running step lets go of the gate.
        public void Stop(InstanceState instance)
        {
            Volatile.Write(ref stoppedInstance, instance);
            TryClean();
        }

        public void Exit()
        {
            Gate.Release();
            TryClean();
        }

        // Whoever sees the stop with the gate free cleans once. A Stop that finds the gate taken is seen by the holder's
        // Exit, which re-checks after letting go.
        void TryClean()
        {
            while (Volatile.Read(ref stoppedInstance) is { } instance && Volatile.Read(ref cleaned) == 0 && Gate.Wait(0))
            {
                try
                {
                    if (Interlocked.Exchange(ref cleaned, 1) == 0) Clean(instance);
                }
                finally { Gate.Release(); }
            }
        }

        void Clean(InstanceState instance)
        {
            foreach (var p in cursed.ToArray())
                foreach (var holder in holders)
                    _ = ReleasePlayerDebuff(p, holder);
            cursed.Clear();
            if (owner is not null && LiveAreaPlayer(owner, instance) is { } live && rings.Count > 0)
                _ = ClearAllEffects(live, rings);
        }
    }
}

using GameServer.Core;
using GameServer.Core.Protocol.Instance;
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
        "Metadata/Monsters/Doedre/Doedre",
        "Metadata/Monsters/Doedre/DoedreStandalone",
        "Metadata/Monsters/Doedre/DoedreGauntlet",
        "Metadata/Monsters/Doedre/DoedreUniqueMap",
    ];
    internal const string CampaignDoedre = "Metadata/Monsters/Doedre/Doedre";
    internal const string CampaignMaligaro = "Metadata/Monsters/Maligaro/Maligaro";
    internal const string CaneToad = "Metadata/Critters/CaneToad/CaneToadDoedre";
    internal const string MaligaroDesecrate = "Metadata/Monsters/Maligaro/MaligaroDesecrate";
    internal const string HarvestArea = "1_4_6_3";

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

    sealed class MaligaroState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly HashSet<uint> Desecrates = [];
        public GameArea? Area;
        public double NextSpawn;
        public bool MaligaroIntro, ShavronneIntro, Engaged, SpawningDesecrate;
        public volatile bool Ended;

        public void StopAndClear(InstanceState instance)
        {
            Ended = true;
            if (Area is { } area && Desecrates.Count > 0)
            {
                RetireMonsters(area, instance.World, Desecrates);
                Desecrates.Clear();
            }
        }
    }
    static readonly RuleTable<InstanceState, MaligaroState> MaligaroStates = new();

    /// <summary>The campaign Harvest trio (1_4_6_3): Maligaro's intro and desecrates begin only when the player
    /// engages him; Shavronne's intro is handled independently of Maligaro's life and proximity.</summary>
    static async Task TickMaligaro(Player player)
    {
        if (player.Instance is not { } instance) return;
        var state = MaligaroStates.GetOrCreateValue(instance);
        (uint Id, SpawnedMonster Monster)? shavIntro = null;
        (uint Id, SpawnedMonster Monster, double Now)? maligaroIntro = null;
        (uint BossId, SpawnedMonster Boss, (int X, int Y) Spot)? spawnPlan = null;
        uint[]? retireDesecrates = null;

        await state.Gate.WaitAsync();
        try
        {
            state.Area = player.Area;
            double now = AreaTime(player);
            var players = ActivePlayers(player);

            // Shavronne's own approach/aggro transition; independent of Maligaro being alive.
            if (!state.ShavronneIntro)
            {
                var shav = player.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == "Metadata/Monsters/Shavronne/Shavronne" && Alive(p.Value));
                if (shav.Value is { } shavBoss)
                {
                    var shavPos = shavBoss.Walk.Position(now);
                    if (shavBoss.Aggro || players.Any(pl => pl.PlayerLife > 0 && Distance(pl.Walk.Position(now), shavPos) <= 125))
                        shavIntro = (shav.Key, shavBoss);
                }
            }

            var bossEntry = player.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == CampaignMaligaro && Alive(p.Value));
            if (bossEntry.Value is not { } boss)
            {
                if (!state.Ended && state.Desecrates.Count > 0)
                {
                    state.Ended = true;
                    retireDesecrates = [.. state.Desecrates];
                    state.Desecrates.Clear();
                }
            }
            else
            {
                var pos = boss.Walk.Position(now);
                bool nearMaligaro = boss.Aggro || players.Any(pl => pl.PlayerLife > 0 && Distance(pl.Walk.Position(now), pos) <= 125);
                if (!state.MaligaroIntro && nearMaligaro)
                    maligaroIntro = (bossEntry.Key, boss, now);
                else if (state.MaligaroIntro && state.Engaged && !state.SpawningDesecrate && now >= state.NextSpawn)
                {
                    state.NextSpawn = now + 6.0;
                    int living = state.Desecrates.Count(id => player.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                    if (living < 3)
                    {
                        var rng = AreaRng(player);
                        var spot = RingSpot(player, pos, rng.NextDouble() * Math.Tau, 12 + rng.NextDouble() * 8);
                        state.SpawningDesecrate = true;
                        spawnPlan = (bossEntry.Key, boss, spot);
                    }
                }
            }
        }
        finally { state.Gate.Release(); }

        if (shavIntro is { } shavTarget)
        {
            if (await SetMonsterTransition(player, shavTarget.Id, shavTarget.Monster, 2, "[Shavronne] Transitionable → 2 (intro)"))
            {
                await state.Gate.WaitAsync();
                try { state.ShavronneIntro = true; }
                finally { state.Gate.Release(); }
            }
        }

        if (retireDesecrates is { Length: > 0 })
        {
            await RetireMonsters(player, retireDesecrates);
            return;
        }

        if (maligaroIntro is { } malTarget)
        {
            if (await SetMonsterTransition(player, malTarget.Id, malTarget.Monster, 2, "[Maligaro] Transitionable → 2 (intro)"))
            {
                await state.Gate.WaitAsync();
                try
                {
                    state.MaligaroIntro = true;
                    state.Engaged = true;
                    state.NextSpawn = malTarget.Now + 2.5;
                }
                finally { state.Gate.Release(); }
            }
        }

        if (spawnPlan is { } plan)
        {
            uint spawnedId = 0;
            try
            {
                spawnedId = await SpawnAdd(player, MaligaroDesecrate, plan.Boss.Level, plan.Spot, plan.BossId, null,
                    rarity: MonsterRarity.Normal, ownedCurrent: () => !state.Ended && Alive(plan.Boss));
            }
            finally
            {
                await state.Gate.WaitAsync();
                try
                {
                    state.SpawningDesecrate = false;
                    if (spawnedId != 0 && !state.Ended)
                        state.Desecrates.Add(spawnedId);
                }
                finally { state.Gate.Release(); }
            }
            if (spawnedId != 0 && Environment.GetEnvironmentVariable("CAMPAIGN_TRACE") == "1")
                Console.WriteLine($"[gateway] MaligaroDesecrate spawned near Maligaro at ({plan.Spot.X}, {plan.Spot.Y})");
        }
    }

    static readonly RuleTable<InstanceState, State> States = new();

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused) return;
        if (player.Layout.Id == HarvestArea) await TickMaligaro(player);
        if (!Areas.Contains(player.Layout.Id) || Zones.Count == 0)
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
            foreach (var pair in MaligaroStates) pair.Value.StopAndClear(pair.Key);
            MaligaroStates.Clear();
        }
    }

    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly List<TimedEffect> rings = [];
        readonly object[] holders = [new(), new(), new()];
        readonly HashSet<Player> cursed = [];
        (int X, int Y)[]? centres;
        (int X, int Y) lastBossPos;
        bool hasBossPos;
        Player? owner;
        InstanceState? stoppedInstance;
        double nextCheck;
        bool bossIntroTransitioned;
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
            lastBossPos = boss.Walk.Position(now);
            hasBossPos = true;

            if (centres is null)
            {
                var players = ActivePlayers(runner);
                var marker = runner.Layout.Id == HarvestArea ? "Metadata/Monsters/Doedre/DoedreArenaMiddle"
                    : ArenaMiddle;
                var middle = AreaPlacements(runner).Of(marker).FirstOrDefault() is { } p ? (p.X, p.Y)
                    : boss.Walk.Position(now);
                if (!players.Any(pl => pl.PlayerLife > 0 && Distance(pl.Walk.Position(now), middle) <= ShowRange)) return;
                if (!bossIntroTransitioned
                    && await SetMonsterTransition(runner, entry.Key, boss, 2, "[Doedre] Transitionable → 2 (intro)"))
                    bossIntroTransitioned = true;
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

            if (!bossIntroTransitioned
                && await SetMonsterTransition(runner, entry.Key, boss, 2, "[Doedre] Transitionable → 2 (intro)"))
                bossIntroTransitioned = true;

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
            if (runner.Layout.Id == HarvestArea && hasBossPos)
            {
                // The campaign Doedre leaves her cane toad behind (CaneToadDoedre) where she fell. After a reload without
                // a known position, do not invent (0, 0).
                var at = lastBossPos;
                uint id = runner.TakeObjectId();
                var obj = new EffectObject(at.X, at.Y, "Metadata/Critters/CaneToad/CaneToadDoedre.ao");
                await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()),
                    $"0x02bb CaneToadDoedre 0x{id:x} at ({at.X}, {at.Y})", wake: true, awaitBirth: false);
                if (Environment.GetEnvironmentVariable("CAMPAIGN_TRACE") == "1")
                    Console.WriteLine($"[gateway] Doedre defeated: CaneToadDoedre spawned at ({at.X}, {at.Y})");
            }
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

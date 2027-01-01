using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The seabed's monster-spawning objects of a run and the monsters that wait for a player: the crab eggs
/// (<c>DeepwaterCrabEggEncounter</c> 1-4), the graves (<c>DeepwaterDrownedGraveEncounter</c>,
/// <c>DeepwaterMeatSackGraveEncounter</c>), the drowned barrel (<c>DeepwaterDrownedBarrelEncounter</c> with a
/// <c>DrownedCrew*BarrelEncounter</c> inside), the Offering of the Drowned's ambush (<c>DeepwaterCursedDucatDrop</c>), and
/// the special rooms' set pieces that wait for a trigger after the light releases them
/// (DeepwaterMonsters.AddSetPieces).
/// <para>What spawns and how comes from client.db <c>TableMonsterSpawners</c> (rows 2874-2889): SpawnsMonsters and their
/// weights, the count (<c>__col33..34</c>), the ring of <c>FindRandomLocationNearLocation( min, max, … )</c> and the
/// grave's <c>SetRotation( spawner.GetOrientation() + 90 )</c>, read at load; the entrance is DeepwaterEntrances'
/// (<c>DoAction( Emerge )</c>). The drowned barrel has no row: one pirate of the three barrel varieties (G).</para>
/// <para>No room file places these objects, so GGG scattered them: G, one per cell at
/// <c>deepwater_seabed_spawner_chance</c> percent, a type picked uniformly; triggered when a player comes within
/// <c>deepwater_seabed_spawner_radius</c> cells of one in the light (the egg's and grave's .ot have no Targetable, so
/// they cannot be clicked). Each tick costs a table lookup while a run has nothing armed, else a walk over its few
/// armed entries with no allocation.</para></summary>
internal static class DeepwaterSpawners
{
    enum Kind { CrabEgg, MeatSackGrave, DrownedGrave, DrownedBarrel }

    const string Objects = "Metadata/Terrain/Leagues/Deepwater/Objects/";
    const string Monsters_ = "Metadata/Monsters/DeepwaterLeague/";
    const string GraveRaiseLog = "raise_01";

    /// <summary>The placeable spawner objects: their kind and type.</summary>
    static readonly (Kind Kind, string Type)[] Types =
    [
        (Kind.CrabEgg, Objects + "DeepwaterCrabEggEncounter"), (Kind.CrabEgg, Objects + "DeepwaterCrabEggEncounter2"),
        (Kind.CrabEgg, Objects + "DeepwaterCrabEggEncounter3"), (Kind.CrabEgg, Objects + "DeepwaterCrabEggEncounter4"),
        (Kind.MeatSackGrave, Objects + "DeepwaterMeatSackGraveEncounter"), (Kind.DrownedGrave, Objects + "DeepwaterDrownedGraveEncounter"),
        (Kind.DrownedBarrel, Objects + "DeepwaterDrownedBarrelEncounter"),
    ];

    /// <summary>The drowned barrel's pirates (no TableMonsterSpawners row: one of them, G).</summary>
    static readonly string[] BarrelPirates =
        [Monsters_ + "DrownedCrewUnarmedBarrelEncounter", Monsters_ + "DrownedCrewAxeBarrelEncounter", Monsters_ + "DrownedCrewHarpoonBarrelEncounter"];

    /// <summary>The grave's <c>DeepwaterGrave01.ao</c> rig (Necropolis Graves/rig.amd): <c>idle_01</c>, <c>raise_01</c>.</summary>
    const uint GraveRaiseClip = 1;

    /// <summary>A TableMonsterSpawners row, as the server uses it.</summary>
    sealed record Row(int AreaLevel, int[] Varieties, int[] Weights, int Min, int Max, int Near, int Far, bool Turn);

    static Dictionary<string, List<Row>> Rows = new(StringComparer.Ordinal);
    static Dictionary<string, StateMachineData?> States = new(StringComparer.Ordinal);
    static readonly Regex Ring = new(@"FindRandomLocationNearLocation\(\s*(\d+)\s*,\s*(\d+)", RegexOptions.Compiled);

    public static void LoadGameData()
    {
        var rows = new Dictionary<string, List<Row>>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("TableMonsterSpawners"))
        {
            if (r.Text("Metadata") is not { } type || !type.StartsWith("Metadata/Terrain/Leagues/Deepwater/Objects/", StringComparison.Ordinal)) continue;
            string script = r.TextOrNull("Script1") ?? "";
            var ring = Ring.Match(script);
            int[] varieties = [.. r.Ints("SpawnsMonsters")];
            int[] weights = [.. r.Ints("__col28")];
            if (weights.Length != varieties.Length) weights = [.. varieties.Select(_ => 1)];
            int min = r.IntOrNull("__col33") ?? 1, max = r.IntOrNull("__col34") ?? min;
            (rows.TryGetValue(type, out var list) ? list : rows[type] = []).Add(new Row(r.IntOrNull("AreaLevel") ?? 1, varieties, weights,
                Math.Max(1, min), Math.Max(min, max), ring.Success ? int.Parse(ring.Groups[1].Value) : 0, ring.Success ? int.Parse(ring.Groups[2].Value) : 0,
                script.Contains("GetOrientation() + 90", StringComparison.Ordinal)));
        }
        foreach (var list in rows.Values) list.Sort((a, b) => a.AreaLevel.CompareTo(b.AreaLevel));
        Rows = rows;
        States = DeepwaterLoot.StatesOf(Types.Select(t => t.Type).ToHashSet(StringComparer.Ordinal));
    }

    static Row? RowFor(string type, int level)
    {
        if (!Rows.TryGetValue(type, out var list)) return null;
        Row? found = null;
        foreach (var row in list) if (row.AreaLevel <= level) found = row;
        return found ?? (list.Count > 0 ? list[0] : null);
    }

    static int SettingOr(string key, int fallback) =>
        SystemSettings.Default.Values.TryGetValue(key, out var v) && double.IsFinite(v) ? (int)Math.Clamp(v, 0, 10_000) : fallback;

    // ---- per run ----

    sealed class Spawner
    {
        public required Kind Kind { get; init; }
        public required string Type { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public float Rotation { get; init; }
        public uint Id { get; init; }
        public bool Triggered { get; set; }
    }

    sealed class State
    {
        public readonly List<Spawner> Spawners = [];
        /// <summary>Set-piece monsters released by the light and held for a player (id, place, entrance).</summary>
        public readonly List<(uint Id, int X, int Y, DeepwaterEntrances.Entrance Entrance)> Held = [];
        /// <summary>Untriggered spawners plus held monsters: the tick returns at once while 0.</summary>
        public int Armed;
    }

    static readonly ConditionalWeakTable<DeepwaterRun, State> Runs = new();

    static QuestObjectTypes.Info? Info(string type) =>
        QuestObjectTypes.Find(type) is { } info && QuestObject.CanSerialize(info.Components, States.GetValueOrDefault(type) is not null) ? info : null;

    // ---- the plan ----

    // G: the clear ring around the start Bathysphere and the spacing from the run's other objects.
    const int StartClear = 36, Apart = 15, Tries = 60;

    /// <summary>The run's spawner objects (once, at the run's start): per cell with packs, one at
    /// <c>deepwater_seabed_spawner_chance</c> percent (G 35), its type uniform over those the server can write (G), on
    /// walkable ground 15 cells from the run's other objects and traps (G).</summary>
    public static void Plan(Player player, DeepwaterRun run, Action<string> log)
    {
        var state = Runs.GetValue(run, _ => new());
        int chance = SettingOr("deepwater_seabed_spawner_chance", 35);
        var types = Types.Where(t => Info(t.Type) is not null).ToArray();
        if (chance <= 0 || types.Length == 0) return;
        var layout = player.Layout;
        var random = new Random(AreaPopulation.PopulationSeed(layout.Hash, player.Seed) ^ 0x44575350);
        var start = run.Board.Cells[0].Point("bathysphere") ?? run.Board.Cells[0].Point("default") ?? (layout.SpawnX, layout.SpawnY);
        List<(int X, int Y)> taken;
        lock (run.Gate) taken = [.. run.Things.Select(t => (t.X, t.Y)), .. run.Traps.Select(t => (t.X, t.Y))];
        var placed = new List<string>();
        foreach (var cell in run.Board.Cells)
        {
            // Kishara's Rest places no packs, and its whole arena counts as lit.
            if (cell.BiomeArea is null || cell.Room is DeepwaterVelka.BarrierRoom or DeepwaterVelka.ArenaRoom || random.Next(100) >= chance) continue;
            var (kind, type) = types[random.Next(types.Length)];
            for (int t = 0; t < Tries; t++)
            {
                int x = random.Next(cell.X0, cell.X1), y = random.Next(cell.Y0, cell.Y1);
                if (!layout.WalkableFor(x, y, 2) || Near((x, y), start, StartClear) || taken.Any(c => Near((x, y), c, Apart))) continue;
                taken.Add((x, y));
                lock (state)
                {
                    state.Spawners.Add(new Spawner { Kind = kind, Type = type, X = x, Y = y, Rotation = (float)(random.NextDouble() * Math.Tau), Id = player.TakeObjectId() });
                    state.Armed++;
                }
                placed.Add($"{type.Split('/')[^1]} cell {cell.Index} ({x}, {y})");
                break;
            }
        }
        log($"Allflame seabed spawners: {placed.Count} ({string.Join(", ", placed)})");
    }

    static bool Near((int X, int Y) a, (int X, int Y) b, int distance)
    {
        long dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy < (long)distance * distance;
    }

    // ---- the objects ----

    /// <summary>Creates the run's spawner objects on this connection, as they are now (a triggered one in its end state).</summary>
    public static async Task Show(Player player, DeepwaterRun run)
    {
        if (!Runs.TryGetValue(run, out var state)) return;
        Spawner[] spawners;
        lock (state) spawners = [.. state.Spawners];
        foreach (var s in spawners) await Create(player, s);
    }

    static StateMachineData? StatesOf(Spawner s)
    {
        if (States.GetValueOrDefault(s.Type) is not { } states) return null;
        int done = s.Triggered ? 1 : 0;
        // located 0 puts it on the lantern pointer's list (globals.deepwater_poi); break 1 is the barrel's open.
        // Leave activated at 0 on DeepwaterTableSpawnerObjectBase subclasses: their .ot has no Targetable component,
        // while the base's on_or_create_state_activated_1 runs DisableTargetable() and fails GEAL without it.
        return s.Kind == Kind.DrownedBarrel ? states.Set("break", done)
            : states.Set("triggered", done).Set("located", done);
    }

    static async Task Create(Player player, Spawner s)
    {
        if (Info(s.Type) is not { } info) return;
        var blob = new QuestObject(s.X, s.Y, info.Components, s.Rotation, null, null,
            TransitionState: (byte)(s.Triggered ? info.States : 1)) { StateMachine = StatesOf(s) }.Blob();
        var modPlayer = PlayerOf(player);
        if (!await global::Game.SendWorldCreate(modPlayer, s.Id, InstanceEntities.CreateObject(s.Id, InstanceEntities.ObjectTypeHash(s.Type), blob),
            $"0x02bb Allflame seabed spawner 0x{s.Id:x} {s.Type.Split('/')[^1]} at ({s.X}, {s.Y}){(s.Triggered ? " (triggered)" : "")}")) return;
        await global::Game.SendWorldRecord(modPlayer, s.Id, InstanceProtocol.EnterWakeZone(s.Id));
        if (info.Blocking) player.SetObjectBlocker(s.Id, s.X, s.Y, Math.Max(1, info.Size), info.ActorOrChest,
            collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(s.Type));
    }

    // The trigger as a change on every connection: the states (the barrel's open), the Transitionable's last state, and
    // the grave's raise_01 (its rig's clip 1; the .ot has no handler that plays it).
    static async Task SendTriggered(Player player, Spawner s)
    {
        if (Info(s.Type) is not { } info) return;
        var modPlayer = PlayerOf(player);
        int machine = info.Components.ToList().IndexOf("StateMachine");
        if (machine >= 0 && StatesOf(s) is { } states)
            await global::Game.SendWorldRecord(modPlayer, s.Id, InstanceEntities.StateMachineUpdate(s.Id, (byte)machine, states),
                $"0x02bc Allflame seabed spawner 0x{s.Id:x} triggered");
        if (QuestObject.TransitionableIndex(info.Components) is int t and >= 0)
            await global::Game.SendWorldRecord(modPlayer, s.Id, InstanceEntities.TransitionableUpdate(s.Id, (byte)t, (byte)info.States),
                $"0x02bc Allflame seabed spawner 0x{s.Id:x} Transitionable → {info.States}");
        if (s.Kind is Kind.MeatSackGrave or Kind.DrownedGrave)
            await global::Game.SendWorldRecord(modPlayer, s.Id, InstanceProtocol.AnimationUpdate(s.Id, 0, GraveRaiseClip, 1),
                $"0x01b2 Allflame grave 0x{s.Id:x} plays {GraveRaiseLog}");
    }

    // ---- held set pieces ----

    /// <summary>A set-piece monster the light released (DeepwaterMonsters), held in its waiting pose until a player comes
    /// near or hits it.</summary>
    public static void HoldForTrigger(DeepwaterRun run, uint id, int x, int y, DeepwaterEntrances.Entrance entrance)
    {
        var state = Runs.GetValue(run, _ => new());
        lock (state)
        {
            state.Held.Add((id, x, y, entrance));
            state.Armed++;
        }
    }

    // ---- tick ----

    // G: how near a player comes before a held set piece makes its entrance.
    const int SetPieceRadius = 25;

    /// <summary>Each tick of a run: an armed spawner in the light with a player within its radius is triggered; a held
    /// set piece with a player within 25 cells (G), or that was hit, makes its entrance.</summary>
    public static async Task Tick(IModuleContext module, Player player, DeepwaterRun run)
    {
        if (!Runs.TryGetValue(run, out var state) || Volatile.Read(ref state.Armed) == 0
            || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        double now = AreaTime(player);
        var at = player.Walk.Position(now);
        int radius = SettingOr("deepwater_seabed_spawner_radius", 20);
        Spawner? due = null;
        (uint Id, int X, int Y, DeepwaterEntrances.Entrance Entrance) wake = default;
        lock (state)
        {
            foreach (var s in state.Spawners)
                if (!s.Triggered && Near(at, (s.X, s.Y), radius) && run.InLight((s.X, s.Y), now))
                {
                    s.Triggered = true;
                    state.Armed--;
                    due = s;
                    break;
                }
            for (int i = 0; i < state.Held.Count && due is null; i++)
            {
                var h = state.Held[i];
                bool gone = !player.Area.Monsters.TryGetValue(h.Id, out var m) || m.Dead;
                // Its hold lost (the instance's monsters kept and created again while nobody was in it): it goes at once,
                // rather than fight in its waiting pose (or unseen, the octopus).
                if (!gone && !Near(at, (h.X, h.Y), SetPieceRadius) && m!.Life >= m.MaxLife && double.IsPositiveInfinity(m.BusyUntil)) continue;
                state.Held.RemoveAt(i);
                state.Armed--;
                if (!gone) wake = h;
                break;
            }
        }
        if (wake.Id != 0)
        {
            await DeepwaterEntrances.Play(player, wake.Id, wake.Entrance, "Allflame set piece");
            return;
        }
        if (due is null) return;
        module.Log($"{CharacterName(player)}: Allflame seabed spawner {due.Type.Split('/')[^1]} at ({due.X}, {due.Y}) triggered");
        await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), due.Id, member => SendTriggered(member, due));
        if (due.Kind == Kind.DrownedBarrel)
        {
            var random = AreaRng(player);
            if (Monsters.Find(BarrelPirates[random.Next(BarrelPirates.Length)]) is { Supported: true } pirate)
                SpawnAt(module, player, run, [(pirate.Row, due.X, due.Y)], due.Rotation, "drowned barrel");
            return;
        }
        SpawnRow(module, player, run, due.Type, due.X, due.Y, due.Rotation, due.Type.Split('/')[^1]);
    }

    // ---- spawns ----

    /// <summary>The spawner row's monsters around <paramref name="x"/>, <paramref name="y"/>: its count, its weighted
    /// varieties, each on walkable ground in the row's ring (at the object itself without one), a grave's turned 90° from
    /// it. Returns the monsters planned (they come over the next seconds, staggered).</summary>
    static int SpawnRow(IModuleContext module, Player player, DeepwaterRun run, string type, int x, int y, float rotation, string what)
    {
        if (RowFor(type, run.Level) is not { Varieties.Length: > 0 } row)
        {
            module.Log($"Allflame seabed spawner: {type} has no TableMonsterSpawners row; nothing spawns");
            return 0;
        }
        var random = AreaRng(player);
        var layout = player.Layout;
        int count = random.Next(row.Min, row.Max + 1);
        var spawns = new List<(int Variety, int X, int Y)>(count);
        int totalWeight = Math.Max(1, row.Weights.Sum());
        for (int i = 0; i < count; i++)
        {
            int roll = random.Next(totalWeight), variety = row.Varieties[^1];
            for (int v = 0; v < row.Varieties.Length; v++) if ((roll -= row.Weights[v]) < 0) { variety = row.Varieties[v]; break; }
            (int X, int Y) spot = (x, y);
            if (row.Far > 0)
                for (int t = 0; t < 24; t++)
                {
                    double angle = random.NextDouble() * Math.Tau, r = row.Near + random.NextDouble() * (row.Far - row.Near);
                    int px = x + (int)Math.Round(Math.Cos(angle) * r), py = y + (int)Math.Round(Math.Sin(angle) * r);
                    if (layout.WalkableFor(px, py, 2)) { spot = (px, py); break; }
                }
            spawns.Add((variety, spot.X, spot.Y));
        }
        SpawnAt(module, player, run, spawns, row.Turn ? rotation + MathF.PI / 2 : (float?)null, what);
        return spawns.Count;
    }

    /// <summary>Spawns <paramref name="spawns"/> one after another, staggered as a buried pack rises, each with its
    /// entrance (DeepwaterMonsters.SpawnOne: the run's level, mods and the lantern stats), on the area's frames after
    /// this returns (never awaited from the tick).</summary>
    static void SpawnAt(IModuleContext module, Player player, DeepwaterRun run, IReadOnlyList<(int Variety, int X, int Y)> spawns, float? rotation, string what) =>
        global::Game.SendAfter(player, 0, async () =>
        {
            int spawned = 0;
            try
            {
                var random = AreaRng(player);
                double start = AreaTime(player);
                for (int i = 0; i < spawns.Count; i++)
                {
                    double wait = start + DeepwaterEntrances.Stagger(i, random) - AreaTime(player);
                    if (wait > 0.02) await AreaDelay(player, wait);
                    if (player.Closed || player.LeavingArea) break;
                    var (variety, sx, sy) = spawns[i];
                    if (await DeepwaterMonsters.SpawnOne(player, run, new AreaPopulation.Spawn(variety, sx, sy, MonsterRarity.Normal, what), wave: false, rotation) != 0)
                        spawned++;
                }
            }
            finally { module.Log($"{CharacterName(player)}: Allflame {what} brings {spawned}/{spawns.Count} monsters"); }
        });

    /// <summary>The Offering of the Drowned's ambush (TableMonsterSpawners row 2884: twelve Lost Crewmen, 40/40/20 unarmed,
    /// axe and harpoon, emerging 25-40 cells from it), when it is used. Called by DeepwaterLoot's reward.</summary>
    public static void CursedDucatAmbush(IModuleContext module, Player player, DeepwaterRun run, int x, int y) =>
        SpawnRow(module, player, run, DeepwaterCursedDucats.DrownedOfferingObject, x, y, 0, "Offering of the Drowned ambush");

    /// <summary>The Brine Coral's golems (row 2889: three Living Coral emerging 15-30 cells from it). Not called: the
    /// <c>DeepwaterBrineCoralEncounter</c> object belongs to the run's objects (DeepwaterLoot), which does not place it
    /// yet; whoever adds it calls this when it is used.</summary>
    public static void BrineCoralGolems(IModuleContext module, Player player, DeepwaterRun run, int x, int y) =>
        SpawnRow(module, player, run, Objects + "DeepwaterBrineCoralEncounter", x, y, 0, "Brine Coral golems");
}

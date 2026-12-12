using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Game;

/// <summary>Nightmare-map ambushes driven by the client table InfluenceAmbushVariations. A row names the map stat that
/// switches it on, the seconds between ambushes (<c>__col2</c>), the min/max spawn distance from the player
/// (<c>__col4</c>/<c>__col5</c>) and the monsters per ambush (<c>__col6</c>); these meanings are estimated from all 22
/// rows, not confirmed in the client. Each live player in the map gets its own timer and the ambush spawns near that
/// player. Only the kinds registered in <see cref="Kinds"/> run (Bloodstained Sawblades, row 16; Drowning Orbs, row 17;
/// Marked Ground, row 20); a new kind is one line there plus its behaviour. Nothing runs outside a map (towns and hideouts have no map mods).</summary>
public static partial class MapAmbushes
{
    public const string Content = "MapAmbushes";

    /// <summary>The map stats whose ambush is implemented, with the behaviour that plays one. The table row is found by
    /// its Stat column (a stats row index, so id - 1), never by a hard-coded row number.</summary>
    static readonly (uint MapStat, Func<IAmbush> Create)[] Kinds =
    [
        (Stat.MapExarchTraps, () => new SearingRunes()),
        (Stat.MapUberSawbladesAmbush, () => new Sawblades()),
        (Stat.MapUberDrowningOrbAmbush, () => new DrowningOrbs()),
        (Stat.MapPlayerPeriodicallyAffectedByRandomMarks, () => new MarkedGround()),
    ];

    /// <summary>One decoded table row.</summary>
    public sealed record Variation(int Row, uint MapStat, double IntervalSeconds, int MinDistance, int MaxDistance, int Count, int[] Monsters);

    static IReadOnlyDictionary<uint, Variation> variations = new Dictionary<uint, Variation>();
    static readonly Store<InstanceState, Field> Fields = new();

    public static void LoadGameData()
    {
        var found = new Dictionary<uint, Variation>();
        foreach (var row in ClientTables.TableOrEmpty("InfluenceAmbushVariations"))
        {
            if (row.IntOrNull("Stat") is not int stat || Array.FindIndex(Kinds, k => k.MapStat == (uint)stat + 1) < 0) continue;
            found[(uint)stat + 1] = new(row.Index, (uint)stat + 1, row.Int("__col2"), row.Int("__col4"), row.Int("__col5"),
                Math.Max(1, row.Int("__col6")), row.Ints("Monsters"));
        }
        // The Exarch daemon has no InfluenceAmbushVariations row. Estimate placement and cadence from the boss fight.
        found[Stat.MapExarchTraps] = new(-1, Stat.MapExarchTraps, 12, 12, 12, 3, [10308]);
        variations = found;
    }

    public static Variation? VariationOf(uint mapStat) => variations.GetValueOrDefault(mapStat);

    static bool Enabled(MapMods? mods)
    {
        if (mods is null) return false;
        if (mods.Get(Stat.MapRareMonstersShaperTouched) > 0) return true;
        foreach (var (stat, _) in Kinds) if (mods.Get(stat) > 0 && variations.ContainsKey(stat)) return true;
        return false;
    }

    public static Func<Player, double, Task>? ForArea(Player player)
    {
        if (!Enabled(MapModsOf(player))) return null;
        return Fields.GetValue(player.Instance, _ => new(player)).Tick;
    }

    public static async Task Leaving(Player player)
    {
        if (!Fields.TryGetValue(player.Instance, out var field)) return;
        await field.Gate.WaitAsync();
        try { await field.Leave(player); }
        finally { field.Gate.Release(); }
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable { public void Dispose() { foreach (var field in Fields) field.Value.Stop(); } }

    /// <summary>The services a behaviour gets from the runner.</summary>
    interface IAmbush
    {
        Task Spawn(Field field, Variation variation, Player runner, (int X, int Y) at, double now);
        /// <summary>Called every step while the ambush is active; <paramref name="present"/> is every player in the instance.</summary>
        Task Step(Field field, Player runner, IReadOnlyList<Player> present, double now);
        void Retire(Field field, GameArea world);
        /// <summary>A player left the instance; drop what is kept for them.</summary>
        void Leave(Player player) { }
    }

    sealed class Field(Player first)
    {
        readonly InstanceState instance = first.Instance;
        readonly GameArea area = first.Area;
        readonly IModuleLifetime? lifetime = CombatLifetime;
        readonly Random rng = new(unchecked((int)first.Seed ^ 0x414d4253));
        readonly List<Player> players = [];
        readonly Dictionary<(uint Stat, Player Player), double> due = [];
        readonly List<(uint Stat, Variation Variation, IAmbush Ambush)> active = [];
        public readonly SemaphoreSlim Gate = new(1);
        readonly ShaperApparitions? shaper = MapModsOf(first)?.Get(Stat.MapRareMonstersShaperTouched) > 0 ? new() : null;
        double step;
        volatile bool stopped;
        public bool Current => !stopped && CurrentGameWork && ReferenceEquals(CombatLifetime, lifetime);
        public readonly List<uint> Shown = [];

        public IEnumerable<Player> Present => players.Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance));
        public InstanceState Instance => instance;

        public async Task Tick(Player player, double seconds)
        {
            await Gate.WaitAsync();
            try
            {
                if (!Current || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
                if (!players.Contains(player))
                {
                    players.Add(player);
                    foreach (var id in Shown) Scenes(player).Add(id);
                }
                if (IsMonsterRunner(player) && !player.Paused) await Step(player, AreaTime(player));
            }
            finally { Gate.Release(); }
        }

        async Task Step(Player runner, double now)
        {
            if (now < step) return;
            step = now + .25;
            if (active.Count == 0 && MapModsOf(runner) is { } mods)
                foreach (var (stat, create) in Kinds)
                    if (mods.Get(stat) > 0 && variations.TryGetValue(stat, out var variation)) active.Add((stat, variation, create()));
            var present = Present.ToArray();
            if (shaper is not null) await shaper.Step(this, runner, present, now);
            if (!Current) return;
            foreach (var (stat, variation, ambush) in active)
            {
                foreach (var player in present)
                {
                    if (!player.Connection.PlayerSent) continue;
                    // A dead player's timer waits, so a resurrection does not meet an orb at once.
                    if (player.PlayerLife == 0) { due[(stat, player)] = now + variation.IntervalSeconds; continue; }
                    if (!due.TryGetValue((stat, player), out var at)) { due[(stat, player)] = now + variation.IntervalSeconds; continue; }
                    if (now < at) continue;
                    due[(stat, player)] = now + variation.IntervalSeconds;
                    for (int n = 0; n < variation.Count && Current; n++)
                        if (Place(runner, player, variation, now) is { } where) await ambush.Spawn(this, variation, runner, where, now);
                }
                if (!Current) return;
                await ambush.Step(this, runner, present, now);
                if (!Current) return;
            }
        }

        (int X, int Y)? Place(Player runner, Player target, Variation variation, double now)
        {
            var origin = target.Walk.Position(now);
            for (int attempt = 0; attempt < 20; attempt++)
            {
                double angle = rng.NextDouble() * Math.Tau;
                int reach = rng.Next(variation.MinDistance, Math.Max(variation.MinDistance, variation.MaxDistance) + 1);
                var want = (X: origin.X + (int)Math.Round(Math.Cos(angle) * reach), Y: origin.Y + (int)Math.Round(Math.Sin(angle) * reach));
                if (runner.Layout.WalkableFor(want.X, want.Y, 1)) return want;
            }
            return null;
        }

        public async Task Leave(Player player)
        {
            players.Remove(player);
            if (shaper is not null) await shaper.Leave(this, player);
            foreach (var key in due.Keys.Where(k => k.Player == player).ToArray()) due.Remove(key);
            foreach (var id in Shown) Scenes(player).Remove(id);
            foreach (var (_, _, ambush) in active) ambush.Leave(player);
            await DrownOrbs.Release(player);
        }

        public void Stop()
        {
            if (stopped) return;
            stopped = true;
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }

        void Retire(GameArea world)
        {
            shaper?.Retire(this, world);
            foreach (var (_, _, ambush) in active) ambush.Retire(this, world);
            foreach (var player in players)
            {
                foreach (var id in Shown) Scenes(player).Remove(id);
                if (!player.Closed) _ = DrownOrbs.Release(player);
            }
            Shown.Clear(); active.Clear(); due.Clear(); players.Clear();
        }
    }

    /// <summary>Bloodstained Sawblades (row 16, daemon 9212 UltimatumDaemonSawbladeUberMaps): the daemon's skill GE 8642 is a
    /// <c>move_daemon</c> whose MoveDaemon row 94 names 3 blades (variety 4885, GE 11919 geometry hit and GE 5757 blood
    /// ground). As in Ultimatum rank 4 (<see cref="SawBlades"/>) the blades are the monsters: each is spawned near the
    /// ambush point, flies past the nearest player at speed 40, hits along its path with one stack of Corrupted Blood and
    /// leaves blood ground (3.5 s, physical degeneration) that hurts whoever stands in it. The invisible emitter daemon
    /// itself is not spawned (it has no art; its cast is the blades). The blades are left out of the remaining-monsters
    /// count and cannot be damaged. Estimated, not decoded: the flight shape (MoveDaemon row 94's <c>__col2..__col12</c>
    /// are unread, Ultimatum's flight is reused) and the blade life cap (8 s, Ultimatum's; a blade is also removed when its flight ends).
    /// Corrupted Blood is 66 per stack: the hitting blade's base file (MoveDaemonUltimatumSawblade, as Ultimatum's), not the
    /// 200 of the never-spawned emitter daemon; it is in no client table.</summary>
    sealed class Sawblades : IAmbush
    {
        const double Life = 8;
        const int BloodPerStack = 66;
        sealed class Blade(uint id, SpawnedMonster body, double ends)
        { public readonly uint Id = id; public readonly SpawnedMonster Body = body; public readonly double Ends = ends; public double Next; public bool Started; }

        readonly List<Blade> blades = [];
        readonly List<BladeGround> grounds = [];
        readonly Dictionary<Player, ArenaHazards.Exposure> exposures = [];
        MonsterCatalog.Variety? blade;
        int count;
        bool resolved;
        Random? rng;

        static byte Level(Player player) =>
            (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);

        // The blade variety and count from the daemon's move_daemon skill (as the Ultimatum tables read it).
        bool Resolve(Variation variation)
        {
            if (resolved) return blade is not null;
            resolved = true;
            if (Monsters.All[variation.Monsters[0]] is not { Supported: true, GrantedEffects: [var emitter, ..] }) return false;
            int behaviour = ClientTables.Table("GrantedEffects")[emitter].Int("SkillID");
            var moving = ClientTables.Table("MoveDaemon").FirstOrDefault(r => r.Int("__col0") == behaviour);
            if (moving.IntOrNull("MonsterVarietiesKeys") is not int child
                || Monsters.All[child] is not { Supported: true, GrantedEffects.Count: >= 2 } found) return false;
            count = Math.Clamp(moving.Int("__col1"), 1, 8);
            blade = found;
            return true;
        }

        static double Dist((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

        public async Task Spawn(Field field, Variation variation, Player runner, (int X, int Y) at, double now)
        {
            if (!Resolve(variation)) return;
            rng ??= new(unchecked((int)runner.Seed ^ 0x53415742));
            byte areaLevel = Level(runner);
            var skills = blade!.GrantedEffects!.Select((effect, i) => new MonsterKitSkill(effect,
                BossKits.AttackFor(runner, blade, areaLevel, effect, (ushort)(0x4000 + i)) with
                { NoContact = true, Damage = DamagePacket.Empty, Effect = effect }, 0)).ToArray();
            double turn = rng.NextDouble() * Math.Tau;
            for (int n = 0; n < count && field.Current; n++)
            {
                double angle = turn + n * Math.Tau / count;
                var where = runner.Layout.Near((at.X + (int)Math.Round(Math.Cos(angle) * 3), at.Y + (int)Math.Round(Math.Sin(angle) * 3)));
                uint id = await SpawnMonster(runner, blade, areaLevel, MonsterRarity.Normal, where.X, where.Y,
                    extraKit: skills, instanceOwned: true, scripted: true, nonBlocking: true,
                    owned: (_, body) => { body.NoRewards = true; body.DamageImmune = true; body.ExcludedFromRemaining = true; body.Attack = skills.FirstOrDefault()?.Attack; },
                    ownedCurrent: () => field.Current);
                if (id == 0 || !field.Current || !runner.Area.Monsters.TryGetValue(id, out var spawned)) continue;
                blades.Add(new Blade(id, spawned, now + Life) { Next = now });
            }
        }

        async Task Remove(Player runner, Blade b)
        {
            blades.Remove(b);
            b.Body.Dead = true; b.Body.Life = 0; b.Body.ActionGeneration++;
            runner.Area.Monsters.Remove(b.Id); runner.Instance.World.MonsterOrigins.TryRemove(b.Id, out _);
            runner.Area.MonstersVersion++;
            await SendWorldRemoval(runner, b.Id, "Sawblade expired");
        }

        public async Task Step(Field field, Player runner, IReadOnlyList<Player> present, double now)
        {
            if (blades.Count == 0 && grounds.Count == 0) { if (exposures.Count > 0) exposures.Clear(); return; }
            byte areaLevel = Level(runner);
            for (int i = blades.Count - 1; i >= 0 && field.Current; i--)
            {
                if (i >= blades.Count) continue; // A deferred unload cleared the list during an await.
                var b = blades[i];
                if (b.Ends <= now) { await Remove(runner, b); continue; }
                if (now < b.Next) continue;
                var here = b.Body.Walk.Position(now);
                Player? target = null; double best = double.MaxValue;
                foreach (var p in present)
                    if (p.PlayerLife > 0 && p.Connection.PlayerSent && !InGracePeriod(p) && Dist(here, p.Walk.Position(now)) is var d && d < best) { best = d; target = p; }
                if (target is null) continue;
                bool started = b.Started;
                if (!started) await SawBlades.Launch(runner, b.Id, b.Body, here, target.Walk.Position(now), now, "Sawblade flight");
                var previous = await SawBlades.Sweep(runner, b.Id, b.Body, blade!, areaLevel, BloodPerStack, started, here, now, present,
                    () => field.Current && !b.Body.Dead);
                if (!field.Current) return;
                await SawBlades.Trail(runner, b.Body, areaLevel, grounds, previous, here, now, "Sawblade blood ground", g =>
                {
                    field.Shown.Add(g.Art);
                    foreach (var player in field.Present) Scenes(player).Add(g.Art);
                }, () => field.Current);
                b.Started = true; b.Next = now + SawBlades.StepSeconds;
                // The flight is over once the blade has arrived (this step swept its last stretch).
                if (started && field.Current && now >= b.Body.Walk.ArrivesAt) await Remove(runner, b);
            }
            for (int i = grounds.Count - 1; i >= 0 && field.Current; i--)
            {
                if (i >= grounds.Count) continue;
                var ground = grounds[i];
                if (now < ground.Until) continue;
                grounds.RemoveAt(i);
                field.Shown.Remove(ground.Art);
                foreach (var player in field.Present) Scenes(player).Remove(ground.Art);
                await SendWorldRemoval(runner, ground.Art, "Sawblade blood expired");
            }
            if (grounds.Count == 0) { exposures.Clear(); return; }
            foreach (var peer in present)
            {
                if (!peer.Connection.PlayerSent || !field.Current) continue;
                if (!exposures.TryGetValue(peer, out var exposure)) exposures[peer] = exposure = new();
                await ArenaHazards.Ground(peer, exposure, now, (position, _) =>
                {
                    double physical = SawBlades.BloodAt(grounds, position);
                    return DamagePacket.Of(DamageType.Physical, physical, physical);
                }, () => field.Current && grounds.Count > 0);
            }
        }

        public void Leave(Player player) => exposures.Remove(player);

        public void Retire(Field field, GameArea world)
        {
            foreach (var b in blades)
            {
                b.Body.Dead = true; b.Body.Life = 0; b.Body.ActionGeneration++;
                world.Monsters.Remove(b.Id); field.Instance.World.MonsterOrigins.TryRemove(b.Id, out _);
                world.Delta.RemoveSharedObject(b.Id, InstanceProtocol.RemoveObject(b.Id), "Ambush module unloaded");
            }
            foreach (var ground in grounds) world.Delta.RemoveSharedObject(ground.Art, InstanceProtocol.RemoveObject(ground.Art), "Ambush module unloaded");
            blades.Clear(); grounds.Clear(); exposures.Clear();
        }
    }

    /// <summary>Drowning Orbs (row 17, monster 9597 ConsumeBossStalkerOrbUberMaps): one orb per ambush that chases the
    /// nearest player for its life (<c>time_until_death</c> 15 s from the monster's base file) and drowns whoever it
    /// touches. The chase, touch radius and Drowning buff are the Eater of Worlds fight's (<see cref="DrownOrbs"/>); the
    /// orb has no damage stats in the client, so there is no hit tick, only the buff and its slow.</summary>
    sealed class DrowningOrbs : IAmbush
    {
        const double Life = 15;
        static double Dist((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
        sealed class Orb(uint id, (int X, int Y) at, double ends) { public readonly uint Id = id; public (int X, int Y) At = at; public readonly double Ends = ends; public double NextMove; }
        readonly List<Orb> orbs = [];
        // Players this ambush drowned, so Release only runs for them and creates no effect state for the rest.
        readonly HashSet<Player> drowned = [];

        static byte[] Create(uint id, (int X, int Y) at) => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(at.X, at.Y, EaterOfWorldsFight.DrownArt) { Scale = DrownOrbs.Scale }.Blob());

        async Task Hide(Field field, Player runner, uint id)
        {
            field.Shown.Remove(id);
            foreach (var player in field.Present) Scenes(player).Remove(id);
            await SendWorldRemoval(runner, id, "Drowning Orb");
        }

        public async Task Spawn(Field field, Variation variation, Player runner, (int X, int Y) at, double now)
        {
            uint id = field.Instance.World.TakeObjectId();
            var bytes = Create(id, at);
            field.Shown.Add(id);
            if (!await SendWorldCreate(runner, id, () => bytes, "Drowning Orb", still: () => field.Current, wake: true))
            { field.Shown.Remove(id); return; }
            foreach (var player in field.Present) Scenes(player).Add(id);
            orbs.Add(new Orb(id, at, now + Life) { NextMove = now + DrownOrbs.ChaseInterval });
        }

        public async Task Step(Field field, Player runner, IReadOnlyList<Player> present, double now)
        {
            for (int i = orbs.Count - 1; i >= 0 && field.Current; i--)
            {
                if (i >= orbs.Count) continue; // A deferred unload cleared the list during an await.
                var orb = orbs[i];
                if (orb.Ends <= now) { orbs.Remove(orb); await Hide(field, runner, orb.Id); continue; }
                if (now < orb.NextMove) continue;
                orb.NextMove = now + DrownOrbs.ChaseInterval;
                Player? target = null; double best = double.MaxValue;
                foreach (var p in present)
                    if (p.PlayerLife > 0 && Dist(orb.At, p.Walk.Position(now)) is var d && d < best) { best = d; target = p; }
                if (target is null) continue;
                var to = DrownOrbs.Chase(runner, orb.At, target.Walk.Position(now));
                if (to == orb.At) continue;
                orb.At = to;
                // One glide per step on the same object: no re-create, so no monster recount per step.
                await SendWorldRecord(runner, orb.Id, InstanceProtocol.MoveTo(orb.Id, to.X, to.Y,
                    (float)DrownOrbs.ChaseInterval, InstanceProtocol.FollowTerrain), null);
            }
            if (drowned.Count > 0) drowned.RemoveWhere(p => !present.Contains(p));
            foreach (var peer in present)
            {
                Orb? touching = null;
                if (peer.PlayerLife > 0)
                {
                    var at = peer.Walk.Position(now);
                    foreach (var orb in orbs) if (DrownOrbs.Touches(at, orb.At)) { touching = orb; break; }
                }
                // A fixed source (the player), not the orb id, so contacts never stack buff instances.
                if (touching is not null) { await DrownOrbs.Touch(peer, peer.Id); drowned.Add(peer); }
                else if (drowned.Remove(peer)) await DrownOrbs.Release(peer);
            }
        }

        public void Retire(Field field, GameArea world)
        {
            foreach (var orb in orbs) world.Delta.RemoveSharedObject(orb.Id, InstanceProtocol.RemoveObject(orb.Id), "Ambush module unloaded");
            orbs.Clear(); drowned.Clear();
        }
    }

    /// <summary>Marked Ground (row 20, daemon 3017 UberMapModMarkCurseDaemon_): a hidden daemon whose shared state
    /// <c>mark</c> (0..3) makes the client draw a Mark zone (R3.7's .otc reading: 0 and 1 Assassin's, 2 Poacher's,
    /// 3 Warlord's; only the 2:1:1 weighting is a consequence). The daemon drifts for its life, and a player inside its
    /// zone is marked with the matching monster skill's Mark (buff row, duration and stats from GE 1209 / 4047 / 1181),
    /// re-applied at half its duration while inside, so it runs out its own duration after the player leaves. The daemon
    /// is left out of the remaining-monsters count. Estimated, not in the client data: the zone base radius (the usual
    /// 22 curse radius, plus the skill's +24%), the daemon's life (DiesAfterTime has no value) and its drift speed.
    /// What a Mark does to a player today: Assassin's crit chance against self works (Monsters.cs), its +44 crit
    /// multiplier is not read. Poacher's life/mana-when-hit is only read for monster targets (Leech.cs) and its -20%
    /// physical reduction only lowers a positive extra reduction (ChargeEffects.cs floors at 0). Warlord's has no
    /// player-side effect (double stun duration is only read for monsters, HitReaction.cs; leech-when-hit has no reader):
    /// icon only. The charges the marks grant on death and the daemon's own cast (GE 8375, empty action) are not modelled.</summary>
    sealed class MarkedGround : IAmbush
    {
        const double Life = 20, BaseRadius = 22, Speed = 3, MoveEvery = 1;
        const int AssassinEffect = 1209, PoacherEffect = 4047, WarlordEffect = 1181;
        static readonly uint[] AssassinStats = [Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf, Stat.EnemyAdditionalCriticalStrikeMultiplierAgainstSelf];
        static readonly uint[] PoacherStats = [Stat.BaseAdditionalPhysicalDamageReductionPct, Stat.LifeGrantedWhenHitByAttacks, Stat.ManaGrantedWhenHitByAttacks];
        static readonly uint[] WarlordStats = [Stat.EnemyChanceToDoubleStunDurationPctVsSelf, Stat.LifeLeechOnAnyDamageWhenHitByAttackPermyriad, Stat.ManaLeechOnAnyDamageWhenHitByAttackPermyriad];

        sealed record Mark(ushort Buff, double Seconds, double Radius, Dictionary<uint, int> Stats);
        sealed class Zone(uint id, SpawnedMonster body, int mark, (int X, int Y) at, double ends, double heading)
        {
            public readonly uint Id = id; public readonly SpawnedMonster Body = body; public readonly int State = mark;
            public (int X, int Y) At = at; public readonly double Ends = ends; public double Heading = heading, NextMove;
        }

        readonly List<Zone> zones = [];
        // When a player's Mark from a zone is next re-applied (half its duration after the last one).
        readonly Dictionary<(Player Player, uint Zone), double> reapply = [];
        Mark?[]? marks;
        Random? rng;

        static double Dist((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
        static byte Level(Player player) =>
            (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);

        // The client's state 0 and 1 are both Assassin's Mark zones, 2 Poacher's, 3 Warlord's.
        static int KindOf(int state) => state <= 1 ? 0 : state - 1;

        Mark?[] Marks(Player runner)
        {
            if (marks is not null) return marks;
            var catalog = SkillsFor(runner);
            Mark? Build(ushort buff, int effect, uint[] keep)
            {
                var native = GolemData.Skill(catalog, effect, Level(runner)).Stats;
                var stats = new Dictionary<uint, int>();
                foreach (var key in keep) if (native.GetValueOrDefault(key) is var value and not 0) stats[key] = value;
                double seconds = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                if (seconds <= 0 || stats.Count == 0) return null;
                double radius = BaseRadius * Math.Max(0, 1 + native.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d);
                return new Mark(buff, seconds, radius, stats);
            }
            return marks = [Build(77, AssassinEffect, AssassinStats), Build(80, PoacherEffect, PoacherStats), Build(74, WarlordEffect, WarlordStats)];
        }

        public async Task Spawn(Field field, Variation variation, Player runner, (int X, int Y) at, double now)
        {
            if (Monsters.All[variation.Monsters[0]] is not { Supported: true, StateMachine: { } machine } variety) return;
            rng ??= new(unchecked((int)runner.Seed ^ 0x4d41524b));
            int state = rng.Next(4);
            if (Marks(runner)[KindOf(state)] is null) return;
            uint id = await SpawnMonster(runner, variety, Level(runner), MonsterRarity.Normal, at.X, at.Y,
                instanceOwned: true, scripted: true, nonBlocking: true, shape: o => o with { StateMachine = (o.StateMachine ?? machine).Set("mark", state) },
                owned: (_, body) => { body.NoRewards = true; body.DamageImmune = true; body.ExcludedFromRemaining = true; },
                ownedCurrent: () => field.Current);
            if (id == 0 || !field.Current || !runner.Area.Monsters.TryGetValue(id, out var spawned)) return;
            zones.Add(new Zone(id, spawned, state, at, now + Life, rng.NextDouble() * Math.Tau) { NextMove = now + MoveEvery });
        }

        async Task Remove(Player runner, Zone zone)
        {
            zones.Remove(zone);
            var body = zone.Body;
            body.Dead = true; body.Life = 0; body.ActionGeneration++;
            runner.Area.Monsters.Remove(zone.Id); runner.Instance.World.MonsterOrigins.TryRemove(zone.Id, out _);
            runner.Area.MonstersVersion++;
            await SendWorldRemoval(runner, zone.Id, "Marked Ground expired");
        }

        public async Task Step(Field field, Player runner, IReadOnlyList<Player> present, double now)
        {
            for (int i = zones.Count - 1; i >= 0 && field.Current; i--)
            {
                if (i >= zones.Count) continue; // A deferred unload cleared the list during an await.
                var zone = zones[i];
                if (zone.Ends <= now)
                {
                    foreach (var key in reapply.Keys.Where(k => k.Zone == zone.Id).ToArray()) reapply.Remove(key);
                    await Remove(runner, zone);
                    continue;
                }
                if (now < zone.NextMove) continue;
                zone.NextMove = now + MoveEvery;
                zone.Heading += (rng!.NextDouble() - .5) * 1.0;
                var to = (X: zone.At.X + (int)Math.Round(Math.Cos(zone.Heading) * Speed * MoveEvery),
                          Y: zone.At.Y + (int)Math.Round(Math.Sin(zone.Heading) * Speed * MoveEvery));
                if (to == zone.At) continue;
                if (!runner.Layout.WalkableFor(to.X, to.Y, 0)) { zone.Heading = rng.NextDouble() * Math.Tau; continue; }
                zone.At = to;
                zone.Body.Walk.Teleport(to.X, to.Y, now);
                await SendWorldRecord(runner, zone.Id, InstanceProtocol.MoveTo(zone.Id, to.X, to.Y, (float)MoveEvery, InstanceProtocol.FollowTerrain), null);
            }
            if (zones.Count == 0) { reapply.Clear(); return; }
            foreach (var peer in present)
            {
                if (peer.PlayerLife == 0 || !peer.Connection.PlayerSent) continue;
                var at = peer.Walk.Position(now);
                for (int i = 0; i < zones.Count && field.Current; i++)
                {
                    var zone = zones[i];
                    if (Marks(runner)[KindOf(zone.State)] is not { } mark || Dist(at, zone.At) > mark.Radius) continue;
                    if (reapply.TryGetValue((peer, zone.Id), out var due) && now < due) continue;
                    // The arrival grace refuses debuffs: leave the timer unset so the player is marked right after it.
                    if (InGracePeriod(peer)) continue;
                    reapply[(peer, zone.Id)] = now + mark.Seconds / 2;
                    await AddPlayerDebuff(peer, mark.Buff, zone.Id, mark.Stats, mark.Seconds, endsOnDeath: true);
                }
            }
        }

        public void Leave(Player player)
        {
            foreach (var key in reapply.Keys.Where(k => k.Player == player).ToArray()) reapply.Remove(key);
        }

        public void Retire(Field field, GameArea world)
        {
            foreach (var zone in zones)
            {
                zone.Body.Dead = true; zone.Body.Life = 0; zone.Body.ActionGeneration++;
                world.Monsters.Remove(zone.Id); field.Instance.World.MonsterOrigins.TryRemove(zone.Id, out _);
                world.Delta.RemoveSharedObject(zone.Id, InstanceProtocol.RemoveObject(zone.Id), "Ambush module unloaded");
            }
            zones.Clear(); reapply.Clear();
        }
    }
}

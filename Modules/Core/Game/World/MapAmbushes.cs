using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;

/// <summary>Nightmare-map ambushes driven by the client table InfluenceAmbushVariations. A row names the map stat that
/// switches it on, the seconds between ambushes (<c>__col2</c>), the min/max spawn distance from the player
/// (<c>__col4</c>/<c>__col5</c>) and the monsters per ambush (<c>__col6</c>); these meanings are estimated from all 22
/// rows, not confirmed in the client. Each live player in the map gets its own timer and the ambush spawns near that
/// player. Only the kinds registered in <see cref="Kinds"/> run; adding Sawblades (row 16) or Marked Ground (row 20) is
/// one line there plus its behaviour. Nothing runs outside a map (towns and hideouts have no map mods).</summary>
public static class MapAmbushes
{
    public const string Content = "MapAmbushes";

    /// <summary>The map stats whose ambush is implemented, with the behaviour that plays one. The table row is found by
    /// its Stat column (a stats row index, so id - 1), never by a hard-coded row number.</summary>
    static readonly (uint MapStat, Func<IAmbush> Create)[] Kinds =
    [
        (Stat.MapUberDrowningOrbAmbush, () => new DrowningOrbs()),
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
        variations = found;
    }

    public static Variation? VariationOf(uint mapStat) => variations.GetValueOrDefault(mapStat);

    static bool Enabled(MapMods? mods)
    {
        if (mods is null) return false;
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
            foreach (var key in due.Keys.Where(k => k.Player == player).ToArray()) due.Remove(key);
            foreach (var id in Shown) Scenes(player).Remove(id);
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
            foreach (var (_, _, ambush) in active) ambush.Retire(this, world);
            foreach (var player in players)
            {
                foreach (var id in Shown) Scenes(player).Remove(id);
                if (!player.Closed) _ = DrownOrbs.Release(player);
            }
            Shown.Clear(); active.Clear(); due.Clear(); players.Clear();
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
}

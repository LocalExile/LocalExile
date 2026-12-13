using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;

/// <summary>Tempest contacts from ExplodingStormBuffs, including the separate Resplendent player and monster templates.</summary>
public static class MapTempests
{
    public const string Content = "RadiantTempests";
    public const string Type = "Metadata/Effects/Environment/tempest_league/basic_colour/yellow/TempestStorm";
    public const string StateKey = "Map/TempestSequence";
    public const double Interval = 4, ChargeSeconds = 2, BuffSeconds = 20, Radius = 10;
    public sealed record Definition(ushort Row, IReadOnlyDictionary<uint, int> Stats);
    public static Definition? PlayerBuff { get; private set; }
    public static Definition? MonsterBuff { get; private set; }
    static IReadOnlyList<string> components = [];
    static readonly Store<InstanceState, Field> Fields = new();
    sealed record Profile(uint Weight, string Type, IReadOnlyList<string> Components, Definition Player, Definition Monster,
        double PlayerSeconds, double MonsterSeconds, bool Decays = false);

    static readonly Dictionary<string, uint> RoomWeights = new()
    {
        ["massive_storm"] = Stat.MapTempestMassiveStormWeight,
        ["tiny_storm"] = Stat.MapTempestTinyStormWeight,
        ["crit_storm"] = Stat.MapTempestCritStormWeight,
        ["replenishing_storm"] = Stat.MapTempestReplenishingStormWeight,
        ["status_immunity_storm"] = Stat.MapTempestStatusImmunityStormWeight,
        ["corrupted_drops_storm"] = Stat.MapTempestCorruptedDropsWeight,
        ["uber_rarity_storm"] = Stat.MapTempestUberRarityStormWeight,
    };
    static readonly List<Profile> RoomStorms = [];

    public static void LoadGameData()
    {
        Definition? Read(string id)
        {
            var found = ClientTables.TableOrEmpty("BuffTemplates").Where(r => r.Text("Id") == id)
                .Select(r => (ClientRow?)r).FirstOrDefault();
            if (found is not { } template || template.IntOrNull("BuffDefinitionsKey") is not int row) return null;
            var definition = ClientTables.Table("BuffDefinitions")[row];
            var keys = definition.Ints("GrantedStats"); var values = template.Ints("Buff_StatValues");
            return keys.Length == values.Length ? new((ushort)row,
                keys.Zip(values).ToDictionary(s => (uint)s.First + 1, s => s.Second)) : null;
        }
        PlayerBuff = Read("uber_uber_rarity_storm_player");
        MonsterBuff = Read("uber_uber_rarity_storm_monster");
        var objects = ClientTables.TableOrEmpty("object_types")
            .Where(r => r.Text("type")?.EndsWith("/TempestStorm", StringComparison.Ordinal) == true)
            .ToDictionary(r => r.Text("type")!, ObjectTypes.Components);
        components = objects.GetValueOrDefault(Type) ?? [];
        RoomStorms.Clear();
        foreach (var row in ClientTables.TableOrEmpty("ExplodingStormBuffs"))
        {
            if (!RoomWeights.TryGetValue(row.Text("Id") ?? "", out uint weight)
                || row.IntOrNull("MiscObjectsKey") is not int key
                || ClientTables.Table("MiscObjects").Row(key)?.Text("EffectVirtualPath") is not { } path
                || !objects.TryGetValue(path, out var parts) || !QuestObject.CanSerialize(parts)
                || row.IntOrNull("BuffDefinitionsKey1") is not int index) continue;
            var keys = ClientTables.Table("BuffDefinitions")[index].Ints("GrantedStats");
            var values = row.Ints("StatValues");
            if (keys.Length != values.Length) continue;
            var buff = new Definition((ushort)index, keys.Zip(values).ToDictionary(s => (uint)s.First + 1, s => s.Second));
            // [ESTIMATE] The two millisecond durations follow the player/monster order of the templates.
            RoomStorms.Add(new(weight, path, parts, buff, buff, row.Int("__col8") / 1000d, row.Int("__col16") / 1000d));
        }
    }

    public static bool Enabled(MapMods? mods) => mods?.Get(Stat.MapTempestUberRadiatingWeight) > 0;
    static bool Ready => PlayerBuff is not null && MonsterBuff is not null && QuestObject.CanSerialize(components);

    public static void Opening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { } opening || !Enabled(opening.Mods) || !Ready) return;
        request.HandledContent.Add(Content);
        request.ContentWarnings.Add((Content + ".Balance",
            $"area={opening.Area.Id} content={Content}: native player/monster buff values; storm placement, cadence, radius and linear decay use replica calibration"));
    }

    public static Dictionary<uint, int> Values(Definition definition, double elapsed, bool player)
    {
        double factor = Math.Clamp(1 - Math.Max(0, elapsed) / BuffSeconds, 0, 1);
        var stats = definition.Stats.ToDictionary(s => s.Key, s => (int)Math.Truncate(s.Value * factor));
        stats[Stat.IsAffectedByTempest] = factor > 0 ? 1 : 0;
        // The native template's toughness also protects players. Translate that source into the existing final-taken pass.
        if (player && stats.GetValueOrDefault(Stat.MonsterDifficultyTankinessPlusPct) is int toughness and > 0)
            stats[IncomingResourceDefences.ConditionalTakenStat] = -(int)Math.Floor(100 - 10000 / (100d + toughness) + .5);
        return stats;
    }

    // Each temple draws a single storm type from its room's weights. The seed keeps late arrivals
    // and reloads on the same effect without changing the ongoing sequence of telegraph positions.
    static Profile? Select(MapMods mods, uint seed)
    {
        if (Enabled(mods) && Ready)
            return new(Stat.MapTempestUberRadiatingWeight, Type, components, PlayerBuff!, MonsterBuff!, BuffSeconds, BuffSeconds, true);
        int total = RoomStorms.Sum(kind => Math.Max(0, mods.Get(kind.Weight)));
        if (total == 0) return null;
        int roll = new Random(unchecked((int)seed ^ 0x53544f52)).Next(total);
        foreach (var kind in RoomStorms)
        {
            roll -= Math.Max(0, mods.Get(kind.Weight));
            if (roll >= 0) continue;
            double factor = Math.Max(0, 1 + mods.Get(Stat.MapStormBuffDurationPlusPct) / 100d);
            return kind with { PlayerSeconds = kind.PlayerSeconds * factor, MonsterSeconds = kind.MonsterSeconds * factor };
        }
        return null;
    }

    public static Func<Player, double, Task>? ForArea(Player player)
    {
        if (MapModsOf(player) is not { } mods || Select(mods, player.Seed) is not { } kind) return null;
        var field = Fields.GetValue(player.Instance, _ => new(player, kind));
        return field.Tick;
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
    sealed record Storm(uint Id, int X, int Y, double Contact);
    sealed record Boost(double Starts, object Holder);
    sealed record MonsterBoost(uint Id, SpawnedMonster Monster, double Starts);

    sealed class Field(Player first, Profile kind)
    {
        readonly InstanceState instance = first.Instance;
        readonly GameArea area = first.Area;
        readonly IModuleLifetime? lifetime = CombatLifetime;
        readonly List<Player> players = [];
        readonly List<Storm> storms = [];
        readonly Dictionary<Player, Boost> playerBoosts = [];
        readonly Dictionary<SpawnedMonster, MonsterBoost> monsterBoosts = [];
        public readonly SemaphoreSlim Gate = new(1);
        double next, step;
        volatile bool stopped;
        bool Current => !stopped && CurrentGameWork && ReferenceEquals(CombatLifetime, lifetime);
        IEnumerable<Player> Present => players.Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance));

        public async Task Tick(Player player, double seconds)
        {
            await Gate.WaitAsync();
            try
            {
                if (!Current || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
                if (!players.Contains(player))
                {
                    players.Add(player);
                    foreach (var storm in storms) Scenes(player).Add(storm.Id);
                }
                if (IsMonsterRunner(player) && !player.Paused) await Step(player, AreaTime(player));
            }
            finally { Gate.Release(); }
        }

        public async Task Step(Player runner, double now)
        {
            if (!Current || now < step) return;
            step = now + .25;
            foreach (var storm in storms.Where(s => s.Contact <= now).ToArray())
            {
                storms.Remove(storm);
                foreach (var player in Present.ToArray())
                    if (player.PlayerLife > 0 && Distance(player.Walk.Position(now), (storm.X, storm.Y)) <= Radius)
                    {
                        if (!playerBoosts.TryGetValue(player, out var prior)) prior = new(now, new());
                        playerBoosts[player] = prior with { Starts = now };
                    }
                foreach (var (id, monster) in runner.Area.MonstersNear((storm.X, storm.Y), Radius))
                    if (!monster.Dead && monster.Life > 0 && !monster.WorldHidden && monster.Hostile
                        && Distance(monster.Walk.Position(now), (storm.X, storm.Y)) <= Radius)
                    {
                        monsterBoosts[monster] = new(id, monster, now);
                    }
                foreach (var player in Present.ToArray()) Scenes(player).Remove(storm.Id);
                await SendWorldRemoval(runner, storm.Id, "Tempest contacts");
                if (!Current) return;
            }
            foreach (var (player, boost) in playerBoosts.ToArray())
            {
                if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)
                    || now - boost.Starts >= kind.PlayerSeconds)
                {
                    playerBoosts.Remove(player);
                    await ReleasePlayerDebuff(player, boost.Holder);
                }
                else await HoldPlayerDebuff(player, boost.Holder, kind.Player.Row, player.Id,
                    Values(kind.Player, kind.Decays ? now - boost.Starts : 0, true));
                if (!Current) return;
            }
            foreach (var (monster, boost) in monsterBoosts.ToArray())
            {
                if (now - boost.Starts >= kind.MonsterSeconds
                    || !runner.Area.Monsters.TryGetValue(boost.Id, out var current) || !ReferenceEquals(current, monster))
                { ClearMonster(boost); monsterBoosts.Remove(monster); continue; }
                if (monster.Dead || monster.Life == 0)
                {
                    area.Buffs.Clear(boost.Id, kind.Monster.Row, boost.Id);
                    continue; // The accepted death still rolls its loot with the stats it had at contact.
                }
                var stats = Values(kind.Monster, kind.Decays ? now - boost.Starts : 0, false);
                monster.SetTemporaryStats(Content, stats);
                runner.Area.Buffs.Keep(boost.Id, new(kind.Monster.Row, boost.Id,
                    Values: kind.Monster.Stats.Keys.Select(key => unchecked((uint)stats.GetValueOrDefault(key))).ToArray(),
                    U68: Buff.Seconds(kind.MonsterSeconds - (now - boost.Starts)), F6c: 1, KeepInstance: true));
            }
            if (now < next || Present.FirstOrDefault(p => p.PlayerLife > 0) is not { } target) return;
            next = now + Interval;
            int sequence = instance.ContentState.TryGetValue(StateKey, out var saved) && int.TryParse(saved, out var count) ? count : 0;
            instance.ContentState[StateKey] = checked(sequence + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var rng = new Random(unchecked((int)runner.Seed ^ sequence * 397 ^ 0x54454d50));
            var at = target.Walk.Position(now);
            for (int attempt = 0; attempt < 20; attempt++)
            {
                double angle = rng.NextDouble() * Math.Tau; int reach = rng.Next(8, 41);
                var want = (X: at.X + (int)Math.Round(Math.Cos(angle) * reach), Y: at.Y + (int)Math.Round(Math.Sin(angle) * reach));
                if (!runner.Layout.WalkableFor(want.X, want.Y, 1)) continue;
                uint id = instance.World.TakeObjectId();
                var shape = new QuestObject(want.X, want.Y, kind.Components, TransitionState: 0);
                var storm = new Storm(id, want.X, want.Y, now + ChargeSeconds);
                storms.Add(storm);
                if (!await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(kind.Type), shape.Blob()), "Tempest telegraph", still: () => Current, wake: true))
                { storms.Remove(storm); return; }
                if (!Current) return;
                foreach (var player in Present.ToArray()) Scenes(player).Add(id);
                break;
            }
        }

        static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
        void ClearMonster(MonsterBoost boost)
        {
            boost.Monster.RemoveTemporaryStats(Content);
            area.Buffs.Clear(boost.Id, kind.Monster.Row, boost.Id);
        }
        public async Task Leave(Player player)
        {
            players.Remove(player);
            if (playerBoosts.Remove(player, out var boost)) await ReleasePlayerDebuff(player, boost.Holder);
            foreach (var storm in storms) Scenes(player).Remove(storm.Id);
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
            foreach (var (player, boost) in playerBoosts.ToArray()) _ = ReleasePlayerDebuff(player, boost.Holder);
            foreach (var boost in monsterBoosts.Values.ToArray()) ClearMonster(boost);
            foreach (var storm in storms.ToArray())
                world.Delta.RemoveSharedObject(storm.Id,
                    InstanceProtocol.RemoveObject(storm.Id), "Tempest module unloaded");
            foreach (var player in players) foreach (var storm in storms) Scenes(player).Remove(storm.Id);
            storms.Clear(); playerBoosts.Clear(); monsterBoosts.Clear(); players.Clear();
        }
    }
}

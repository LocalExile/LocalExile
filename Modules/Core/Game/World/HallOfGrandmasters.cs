using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

internal static class HallOfGrandmasters
{
    internal const string Area = "MapWorldsPromenadeUnique";
    const string Objects = "Metadata/Terrain/EndGame/MapGrandmasters/Objects/";
    const string Actor = "Metadata/Monsters/Grandmaster/Grandmaster";
    const string StateKey = "HallOfGrandmasters.state";
    static readonly string[] Classes = ["Str", "Int", "StrDexInt", "Dex", "StrDex", "DexInt", "StrInt"];
    static readonly Store<InstanceState, Encounter> Encounters = new();
    static readonly RuleTable<object, Snapshot[]> Catalogs = new();

    internal sealed record Snapshot(string Name, byte Class, byte Level, Dictionary<uint, int> Stats, int[] Skills);
    internal sealed record Fighter(PlacedTileObject Marker, Snapshot Build);
    internal sealed class Wave((int X, int Y) trigger, PlacedTileObject? wall, Fighter[] fighters)
    {
        public readonly (int X, int Y) Trigger = trigger;
        public readonly PlacedTileObject? Wall = wall;
        public readonly Fighter[] Fighters = fighters;
        public readonly List<uint> Spawned = [];
        public CampaignBossHelpers.ArenaGate? Gate;
    }
    internal sealed class Hall(Wave[] waves)
    {
        public readonly Wave[] Waves = waves;
        public PlacedTileObject? Cache;
        public int Next;
    }
    internal sealed class Encounter(Hall[] halls)
    {
        public readonly Hall[] Halls = halls;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly HashSet<Player> HydratedPlayers = new(ReferenceEqualityComparer.Instance);
        public bool Presented;
    }

    sealed record SavedWave(uint[] Spawned, uint GateId, bool GateLocked);
    sealed record SavedHall(int Next, SavedWave[] Waves);
    sealed record SavedState(bool Presented, SavedHall[] Halls);

    internal static Snapshot[] LoadSnapshots(GamePack pack)
    {
        var effects = ClientTables.TableOrEmpty("GrantedEffects").Where(r => !r.IsNull("HASH32") && r.BoolOrNull("IsSupport") != true)
            .GroupBy(r => r.UInt("HASH32")).ToDictionary(g => g.Key, g => g.First().Index);
        var statsTable = ClientTables.TableOrEmpty("Stats");
        var statsByHash = statsTable.Where(r => !r.IsNull("HASH32") && !r.IsNull("Id"))
            .GroupBy(r => r.UInt("HASH32")).ToDictionary(g => g.Key, g => Stat.Of(g.First().Text("Id")!));
        var statsByRow = statsTable.Where(r => !r.IsNull("Id"))
            .ToDictionary(r => r.Index, r => Stat.Of(r.Text("Id")!));

        var grandmasters = ClientTables.TableOrEmpty("Grandmasters");
        HashSet<int> neededMods = [];
        foreach (var row in grandmasters)
            foreach (int modRow in row.Ints("ModsKeys")) neededMods.Add(modRow);
        var modStats = LoadModStats(statsByRow, neededMods);

        Dictionary<string, Snapshot?> parsed = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<Snapshot> results = [];
        foreach (var row in grandmasters)
        {
            if (row.Text("GMFile") is not { Length: > 0 } path) continue;
            int[] modKeys = row.Ints("ModsKeys");
            string key = modKeys.Length == 0 ? path : $"{path}|{string.Join(',', modKeys)}";
            if (!seen.Add(key)) continue;
            if (!parsed.TryGetValue(path, out var baseSnapshot))
                parsed[path] = baseSnapshot = pack.TryRead(path) is { } bytes ? ReadSnapshot(bytes, statsByHash, effects) : null;
            if (baseSnapshot is null) continue;
            if (modKeys.Length == 0) { results.Add(baseSnapshot); continue; }
            var merged = new Dictionary<uint, int>(baseSnapshot.Stats);
            foreach (int modRow in modKeys)
                if (modStats.TryGetValue(modRow, out var pairs))
                    foreach (var (stat, value) in pairs)
                        merged[stat] = ActorScale.Saturate((long)merged.GetValueOrDefault(stat) + value);
            results.Add(baseSnapshot with { Stats = merged });
        }
        return [.. results];
    }

    static Dictionary<int, (uint Stat, int Value)[]> LoadModStats(IReadOnlyDictionary<int, uint> statsByRow, HashSet<int> neededMods)
    {
        Dictionary<int, (uint Stat, int Value)[]> result = [];
        if (neededMods.Count == 0) return result;
        foreach (var row in ClientTables.TableOrEmpty("Mods"))
        {
            if (!neededMods.Contains(row.Index)) continue;
            List<(uint Stat, int Value)>? pairs = null;
            for (int slot = 1; slot <= 8; slot++)
            {
                if (row.IntOrNull($"StatsKey{slot}") is not int statRow
                    || !statsByRow.TryGetValue(statRow, out uint stat) || stat == 0) continue;
                int min = row.IntOrNull($"Stat{slot}Min") ?? 0;
                int max = row.IntOrNull($"Stat{slot}Max") ?? min;
                int value = min == max ? min : (int)(((long)min + max) / 2);
                if (value != 0) (pairs ??= []).Add((stat, value));
            }
            if (pairs is not null) result[row.Index] = [.. pairs];
        }
        return result;
    }

    internal static Snapshot? ReadSnapshot(byte[] bytes, IReadOnlyDictionary<uint, uint> statIds,
        IReadOnlyDictionary<uint, int> effects)
    {
        using var source = new MemoryStream(bytes, writable: false);
        using var reader = new BinaryReader(source);
        try
        {
            if (reader.ReadUInt32() != 0x00314d47) return null; // GM1
            reader.ReadUInt32();
            int statCount = reader.ReadUInt16();
            // The upper two bits are export flags; the lower bits use the Characters row.
            byte characterClass = (byte)(reader.ReadByte() & 0x3f), level = reader.ReadByte();
            int nameLength = reader.ReadByte(), items = reader.ReadByte(), groups = reader.ReadByte(), entries = reader.ReadByte();
            string name = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nameLength));
            if (characterClass >= Classes.Length || level is 0 or > 100 || name.Length == 0) return null;

            Dictionary<uint, int> stats = [];
            for (int i = 0; i < statCount; i++)
            {
                uint hash = reader.ReadUInt32();
                int value = reader.ReadInt32();
                if (statIds.TryGetValue(hash, out uint stat) && stat != 0) stats[stat] = value;
            }

            source.Position += items * 10;
            HashSet<int> skills = [];
            for (int i = 0; i < groups; i++)
            {
                reader.ReadUInt16();
                int gems = reader.ReadUInt16();
                for (int j = 0; j < gems; j++)
                {
                    uint hash = reader.ReadUInt32();
                    reader.ReadByte(); // level
                    reader.ReadByte(); // socket
                    reader.ReadByte(); // quality
                    int gemStats = reader.ReadByte();
                    source.Position += gemStats * 8;
                    if (effects.TryGetValue(hash, out int effect)) skills.Add(effect);
                }
            }
            for (int i = 0; i < entries; i++)
            {
                reader.ReadUInt32();
                int size = reader.ReadUInt16();
                source.Position += size;
            }
            return source.Position == source.Length ? new(name, characterClass, level, stats, [.. skills]) : null;
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    internal static Encounter Plan(IReadOnlyList<PlacedTileObject> objects, uint seed, Snapshot[] snapshots)
    {
        var starts = objects.Where(o => Is(o, "Door2") && o.SourceRoom is not null).ToArray();
        var rooms = objects.Where(o => o.SourceRoom is not null && Is(o, "SpawnMarker"))
            .GroupBy(o => o.SourceRoom!).ToArray();
        if (starts.Length == 0 || rooms.Length == 0 || snapshots.Length == 0) return new([]);
        var walls = objects.Where(o => Is(o, "Forcewall") && o.SourceRoom is not null)
            .ToLookup(o => o.SourceRoom!);
        var queues = starts.ToDictionary(o => o, _ => new List<(double Distance, (int X, int Y) Trigger,
            PlacedTileObject? Wall, PlacedTileObject[] Markers)>());
        foreach (var room in rooms)
        {
            var markers = room.OrderBy(o => o.X).ThenBy(o => o.Y).ToArray();
            var wall = walls[room.Key].FirstOrDefault();
            var at = wall is null ? ((int)markers.Average(o => o.X), (int)markers.Average(o => o.Y)) : (wall.X, wall.Y);
            // The entrance and the arenas of a hall share their orientation. Prefer the same lane among parallel halls.
            var entrance = starts.Where(o => o.SourceRoom!.Orientation == room.Key.Orientation)
                .OrderBy(o => AcrossHall(o, at)).ThenBy(o => Distance(o, at)).FirstOrDefault();
            if (entrance is not null) queues[entrance].Add((Distance(entrance, at), at, wall, markers));
        }

        var order = snapshots.ToArray();
        new Random(unchecked((int)seed)).Shuffle(order.AsSpan());
        int next = 0;
        Hall[] halls = [.. starts.Select(start => new Hall([.. queues[start].OrderBy(record => record.Distance)
            .Select(record => new Wave(record.Trigger, record.Wall,
                [.. record.Markers.Select(marker => new Fighter(marker, order[next++ % order.Length]))]))]))];
        var caches = objects.Where(o => Is(o, "SpawnMarkerChest") && o.SourceRoom is not null)
            .ToLookup(o => o.SourceRoom!);
        foreach (var hall in halls)
            if (hall.Waves.LastOrDefault() is { } last)
                hall.Cache = caches[last.Fighters[0].Marker.SourceRoom!].FirstOrDefault();
        return new(halls);
    }

    internal static bool HasCacheMarkers(Player player) =>
        player.Layout.Level?.RoomObjects.Any(o => Is(o, "SpawnMarkerChest")) == true;

    static async Task Reward(Player player, InstanceState instance, Hall hall)
    {
        if (hall.Cache is not { } marker || !ReferenceEquals(player.Instance, instance)) return;
        var (x, y) = player.Layout.Validated((marker.X, marker.Y));
        var rng = new Random(unchecked((int)player.Seed ^ marker.X * 397 ^ marker.Y));
        var caches = StrongboxCatalog.GrandmasterCaches;
        var request = new MapStrongboxes.SpawnRequest(x, y, null, ServerLevels.AreaLevel(Area), MapModsOf(player) ?? MapMods.None)
            { Unique = caches[rng.Next(caches.Length)] };
        await MapStrongboxes.SpawnAt(player, [request], rng);
    }

    static bool Is(PlacedTileObject point, string name) => string.Equals(point.Type, Objects + name, StringComparison.OrdinalIgnoreCase);
    static double Distance(PlacedTileObject point, (int X, int Y) at) => Dist((point.X, point.Y), at);

    static double AcrossHall(PlacedTileObject entrance, (int X, int Y) at) =>
        Math.Abs((at.X - entrance.X) * Math.Cos(entrance.Rotation) + (at.Y - entrance.Y) * Math.Sin(entrance.Rotation));

    static Encounter? GetEncounter(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance || player.Layout.Level is not { } level)
            return null;
        return Encounters.GetValue(instance, inst =>
        {
            var encounter = Plan(level.RoomObjects, player.Seed, Catalogs.GetValue(ClientTables.CacheKey, _tables =>
                File.Exists(GamePack.DefaultFile) ? LoadSnapshots(GamePack.Default) : []));
            Hydrate(inst, encounter);
            return encounter;
        });
    }

    static void Hydrate(InstanceState instance, Encounter encounter)
    {
        if (!instance.ContentState.TryGetValue(StateKey, out var json)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<SavedState>(json);
            if (saved is null || saved.Halls.Length != encounter.Halls.Length) return;
            encounter.Presented = saved.Presented;
            for (int h = 0; h < encounter.Halls.Length; h++)
            {
                var hall = encounter.Halls[h];
                var savedHall = saved.Halls[h];
                if (savedHall.Waves.Length != hall.Waves.Length) continue;
                hall.Next = Math.Clamp(savedHall.Next, 0, hall.Waves.Length);
                for (int w = 0; w < hall.Waves.Length; w++)
                {
                    var wave = hall.Waves[w];
                    var savedWave = savedHall.Waves[w];
                    wave.Spawned.Clear();
                    wave.Spawned.AddRange(savedWave.Spawned);
                    if (wave.Wall is { } wall && savedWave.GateId != 0)
                        wave.Gate = CampaignBossHelpers.RestoreGate(instance, savedWave.GateId, wall.Type,
                            new(wall.Type, wall.Model, wall.X, wall.Y, wall.Rotation, wall.Z, wall.Code),
                            locked: savedWave.GateLocked, lockedState: 1, unlockedState: 2);
                }
            }
        }
        catch (JsonException) { }
    }

    static void Save(InstanceState instance, Encounter encounter)
    {
        var saved = new SavedState(encounter.Presented, [.. encounter.Halls.Select(hall =>
            new SavedHall(hall.Next, [.. hall.Waves.Select(wave =>
                new SavedWave([.. wave.Spawned], wave.Gate?.Id ?? 0, wave.Gate?.Locked ?? true))]))]);
        instance.ContentState[StateKey] = JsonSerializer.Serialize(saved);
    }

    static async Task EnsurePresentedLocked(Player player, InstanceState instance, Encounter encounter)
    {
        if (!encounter.Presented)
        {
            bool created = false;
            try
            {
                foreach (var wave in encounter.Halls.SelectMany(hall => hall.Waves))
                {
                    if (wave.Wall is not { } wall || wave.Gate is not null) continue;
                    wave.Gate = await CampaignBossHelpers.CreateGate(player, wall.Type,
                        new(wall.Type, wall.Model, wall.X, wall.Y, wall.Rotation, wall.Z, wall.Code),
                        startLocked: true, lockedState: 1, unlockedState: 2);
                    if (wave.Gate is not null) created = true;
                }
                encounter.Presented = true;
                created = true;
            }
            finally
            {
                if (created) Save(instance, encounter);
            }
        }
        foreach (var wave in encounter.Halls.SelectMany(hall => hall.Waves))
            if (wave.Gate is { } gate) await CampaignBossHelpers.PresentGateForPlayer(player, gate);
        lock (encounter.HydratedPlayers) encounter.HydratedPlayers.Add(player);
    }

    public static async Task Enter(Player player)
    {
        if (player.Instance is not { } instance || GetEncounter(player) is not { } encounter) return;
        await encounter.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(player.Instance, instance) || player.Closed || player.LeavingArea) return;
            await EnsurePresentedLocked(player, instance, encounter);
            foreach (var hall in encounter.Halls)
                if (hall.Next == hall.Waves.Length) await Reward(player, instance, hall);
        }
        finally
        {
            encounter.Gate.Release();
        }
    }

    public static Task Leaving(Player player)
    {
        if (player.Instance is not { } instance || !Encounters.TryGetValue(instance, out var encounter))
            return Task.CompletedTask;
        lock (encounter.HydratedPlayers) encounter.HydratedPlayers.Remove(player);
        CampaignBossHelpers.ReleaseGatesForPlayer(player,
            encounter.Halls.SelectMany(hall => hall.Waves).Select(wave => wave.Gate).OfType<CampaignBossHelpers.ArenaGate>());
        return Task.CompletedTask;
    }

    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance || GetEncounter(player) is not { } encounter
            || player.PlayerLife == 0 || !encounter.Gate.Wait(0)) return;
        var area = player.Area;
        bool Current() => ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea;
        try
        {
            if (!Current()) return;
            bool hydrated;
            lock (encounter.HydratedPlayers) hydrated = encounter.HydratedPlayers.Contains(player);
            if (!encounter.Presented || !hydrated)
            {
                await EnsurePresentedLocked(player, instance, encounter);
                if (!Current()) return;
            }
            var at = player.Walk.Position(AreaTime(player));
            bool dirty = false;
            foreach (var hall in encounter.Halls)
            {
                if (!Current() || hall.Next == hall.Waves.Length) continue;
                var wave = hall.Waves[hall.Next];
                if (wave.Spawned.Count < wave.Fighters.Length)
                {
                    if (Dist(at, wave.Trigger) > (wave.Wall is null ? 45 : 28)) continue;
                    foreach (var fighter in wave.Fighters.Skip(wave.Spawned.Count))
                    {
                        var build = fighter.Build;
                        if (Monsters.Find(Actor + Classes[build.Class]) is not { Supported: true } variety) break;
                        var mods = new MonsterModEffects(build.Stats);
                        var kit = BossKits.KitFromEffects(player, variety, build.Level, build.Skills, mods);
                        var marker = fighter.Marker;
                        uint shield = EnergyShield(build);
                        uint id = await SpawnMonster(player, variety, build.Level, MonsterRarity.Unique, marker.X, marker.Y,
                            name: build.Name, log: false, alone: false, unrisen: false, rotation: marker.Rotation,
                            owned: (_, monster) => { monster.Aggro = true; monster.NoRewards = true; },
                            ownedCurrent: Current, extraMods: MonsterModSet.None with { Effects = mods },
                            ownedMaximumLife: Life(build), ownedMaximumEnergyShield: shield,
                            ownedEnergyShield: shield, ownedKit: kit.Count > 0 ? kit : null);
                        if (id == 0) break;
                        wave.Spawned.Add(id);
                        dirty = true;
                    }
                }
                if (wave.Spawned.Count != wave.Fighters.Length) continue;
                if (wave.Gate is { Locked: true } gate)
                {
                    await CampaignBossHelpers.SetGateLocked(player, gate, false);
                    dirty = true;
                }
                if (wave.Spawned.All(id => Defeated(area, id)))
                {
                    hall.Next++;
                    dirty = true;
                    if (hall.Next == hall.Waves.Length)
                    {
                        Save(instance, encounter);
                        dirty = false;
                        await Reward(player, instance, hall);
                    }
                }
            }
            if (dirty) Save(instance, encounter);
        }
        finally
        {
            encounter.Gate.Release();
        }
    }

    static uint Life(Snapshot build)
    {
        if (build.Stats.GetValueOrDefault(Stat.KeystoneChaosInoculation) != 0) return 1;
        long basis = 38L + 12L * build.Level + build.Stats.GetValueOrDefault(Stat.BaseMaximumLife)
            + build.Stats.GetValueOrDefault(Stat.Strength) / 2;
        return (uint)Math.Clamp(basis * (100L + build.Stats.GetValueOrDefault(Stat.MaximumLifePlusPct)) / 100, 1, int.MaxValue);
    }

    static uint EnergyShield(Snapshot build)
    {
        if (build.Stats.GetValueOrDefault(Stat.NoEnergyShield) != 0) return 0;
        long basis = build.Stats.GetValueOrDefault(Stat.BaseMaximumEnergyShield);
        long increase = build.Stats.GetValueOrDefault(Stat.MaximumEnergyShieldPlusPct)
            + build.Stats.GetValueOrDefault(Stat.Intelligence) / 5;
        return (uint)Math.Clamp(basis * (100 + increase) / 100, 0, int.MaxValue);
    }

    static bool Defeated(GameArea area, uint id) =>
        (!area.Monsters.TryGetValue(id, out var monster) && !area.DormantMonsters.TryGetValue(id, out monster))
        || monster.Dead || monster.Life == 0;
}

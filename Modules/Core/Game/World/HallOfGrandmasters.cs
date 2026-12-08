using System.Runtime.CompilerServices;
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
        public int Next;
    }
    internal sealed class Encounter(Hall[] halls)
    {
        public readonly Hall[] Halls = halls;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Presented;
    }

    internal static Snapshot[] LoadSnapshots(GamePack pack)
    {
        var effects = ClientTables.TableOrEmpty("GrantedEffects").Where(r => !r.IsNull("HASH32") && r.BoolOrNull("IsSupport") != true)
            .GroupBy(r => r.UInt("HASH32")).ToDictionary(g => g.Key, g => g.First().Index);
        var stats = ClientTables.TableOrEmpty("Stats").Where(r => !r.IsNull("HASH32") && !r.IsNull("Id"))
            .GroupBy(r => r.UInt("HASH32")).ToDictionary(g => g.Key, g => Stat.Of(g.First().Text("Id")!));
        return [.. ClientTables.TableOrEmpty("Grandmasters").Select(r => r.Text("GMFile")).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => pack.TryRead(path) is { } bytes ? ReadSnapshot(bytes, stats, effects) : null).OfType<Snapshot>()];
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
        return new(halls);
    }

    static bool Is(PlacedTileObject point, string name) => string.Equals(point.Type, Objects + name, StringComparison.OrdinalIgnoreCase);
    static double Distance(PlacedTileObject point, (int X, int Y) at) => Dist((point.X, point.Y), at);

    static double AcrossHall(PlacedTileObject entrance, (int X, int Y) at) =>
        Math.Abs((at.X - entrance.X) * Math.Cos(entrance.Rotation) + (at.Y - entrance.Y) * Math.Sin(entrance.Rotation));

    public static async Task Enter(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance || player.Layout.Level is not { } level)
            return;
        var encounter = Encounters.GetValue(instance, _ =>
            Plan(level.RoomObjects, player.Seed, Catalogs.GetValue(ClientTables.CacheKey, _tables =>
                File.Exists(GamePack.DefaultFile) ? LoadSnapshots(GamePack.Default) : [])));
        await encounter.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(player.Instance, instance) || player.Closed || player.LeavingArea) return;
            if (!encounter.Presented)
            {
                foreach (var wave in encounter.Halls.SelectMany(hall => hall.Waves))
                {
                    if (wave.Wall is not { } wall || wave.Gate is not null) continue;
                    wave.Gate = await CampaignBossHelpers.CreateGate(player, wall.Type,
                        new(wall.Type, wall.Model, wall.X, wall.Y, wall.Rotation, wall.Z, wall.Code),
                        startLocked: true, lockedState: 1, unlockedState: 2);
                }
                encounter.Presented = true;
            }
            foreach (var wave in encounter.Halls.SelectMany(hall => hall.Waves))
                if (wave.Gate is { } gate) CampaignBossHelpers.SyncGateForPlayer(player, gate);
        }
        finally
        {
            encounter.Gate.Release();
        }
    }

    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance || !Encounters.TryGetValue(instance, out var encounter)
            || !encounter.Presented || player.PlayerLife == 0 || !encounter.Gate.Wait(0)) return;
        var area = player.Area;
        bool Current() => ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea;
        try
        {
            var at = player.Walk.Position(AreaTime(player));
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
                    }
                }
                if (wave.Spawned.Count != wave.Fighters.Length) continue;
                if (wave.Gate is { Locked: true } gate) await CampaignBossHelpers.SetGateLocked(player, gate, false);
                if (wave.Spawned.All(id => Defeated(area, id))) hall.Next++;
            }
        }
        finally
        {
            encounter.Gate.Release();
        }
    }

    static uint Life(Snapshot build)
    {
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

using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

internal static class CowardsTrial
{
    internal const string Area = "MapWorldsCursedCryptUnique";
    internal const string Boss = "Metadata/Monsters/Necromancer/NecromancerUniqueMapBoss";
    const string Objects = "Metadata/Terrain/EndGame/MapCowardsTrial/Objects/";
    const string Markers = "Metadata/Monsters/Skeletons/CowardsTrial/";
    static readonly string[] Rooms = ["arena_1.arm", "arena_2.arm", "arena_3.arm", "boss_1.arm"];
    static readonly string[] SpawnerComponents = ["Positioned", "BaseEvents", "Animated", "Transitionable"];
    static readonly byte StateComponent = (byte)QuestObject.TransitionableIndex(SpawnerComponents);
    static readonly Store<InstanceState, Encounter> Encounters = new();
    static readonly int[][] FloorRows = [[7855, 7856, 7865], [7857, 7869, 7870],
        [7866, 7867, 7874], [7877, 7878, 7879]];
    static readonly (uint Stat, int Row)[] WaveMods =
    [
        (Stat.MapCowardsTrialExtraGhosts, 7881),
        (Stat.MapCowardsTrialExtraOriathCitizens, 7890),
        (Stat.MapCowardsTrialExtraPhantasms, 7884),
        (Stat.MapCowardsTrialExtraRagingSpirits, 7898),
        (Stat.MapCowardsTrialExtraRhoas, 7889),
        (Stat.MapCowardsTrialExtraSkeletonCannons, 7896),
        (Stat.MapCowardsTrialExtraZombies, 7886),
    ];

    internal sealed record Arena(PlacedRoom Room, PlacedTileObject[] Visuals, PlacedTileObject[] Basic,
        PlacedTileObject[] Theme, PlacedTileObject? BossMarker)
    {
        public bool Contains((int X, int Y) at) =>
            at.X >= Room.X * 23 && at.X < (Room.X + Room.Width) * 23
            && at.Y >= Room.Y * 23 && at.Y < (Room.Y + Room.Height) * 23;
    }

    sealed record Spawn(PlacedTileObject Marker, int Row, MonsterRarity Rarity);
    sealed class Encounter(Arena[] arenas, MapMods? mods)
    {
        public readonly Arena[] Arenas = arenas;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly int[] ExtraRows = [.. WaveMods.Where(w => mods?.Get(w.Stat) > 0).Select(w => w.Row)];
        public readonly List<uint> Visuals = [];
        public readonly List<uint> Monsters = [];
        public int Floor, Wave, NextSpawn;
        public Spawn[]? Pending;
    }

    internal static Arena[] Plan(IReadOnlyList<PlacedTileObject>? objects)
    {
        if (objects is null) return [];
        var result = new List<Arena>();
        for (int floor = 0; floor < Rooms.Length; floor++)
        {
            var selected = objects.Where(o => o.SourceRoom is { } room && room.Room.Path.EndsWith(
                "/mapcowardstrial/rooms/" + Rooms[floor], StringComparison.OrdinalIgnoreCase)).ToArray();
            var visuals = selected.Where(o => o.Type.Equals(Objects + "Spawner", StringComparison.OrdinalIgnoreCase)
                || o.Type.Equals(Objects + "BossSpawner", StringComparison.OrdinalIgnoreCase)).ToArray();
            var basic = selected.Where(o => o.Type.StartsWith(Markers, StringComparison.OrdinalIgnoreCase)
                && o.Type.Contains("BasicSpawner", StringComparison.OrdinalIgnoreCase)).ToArray();
            var theme = selected.Where(o => o.Type.StartsWith(Markers, StringComparison.OrdinalIgnoreCase)
                && o.Type.Contains("ThemeSpawner", StringComparison.OrdinalIgnoreCase)).ToArray();
            var boss = selected.FirstOrDefault(o => o.Type.Equals(Markers + "CowardsTrialBossSpawner", StringComparison.OrdinalIgnoreCase));
            if (visuals.Length == 0 || basic.Length == 0 || theme.Length == 0
                || floor == Rooms.Length - 1 && boss is null) return [];
            result.Add(new(visuals[0].SourceRoom!, visuals, basic, theme, boss));
        }
        return [.. result];
    }

    // The original intra-area links provide the paired endpoints, including the backtracking links.
    internal static int ForwardGate(Arena[] arenas, AreaTransitionObject transition)
    {
        if (transition.TeleportTo is not { } destination) return -1;
        for (int i = 0; i + 1 < arenas.Length; i++)
            if (arenas[i].Contains((transition.GridX, transition.GridY)) && arenas[i + 1].Contains(destination))
                return i;
        return -1;
    }

    internal static bool UsesNativeLayout(Player player) => State(player) is not null;

    static Encounter? State(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance) return null;
        if (Encounters.TryGetValue(instance, out var state)) return state;
        return Plan(player.Layout.Level?.RoomObjects) is { Length: 4 } arenas
            ? Encounters.GetValue(instance, _ => new(arenas, MapModsOf(player))) : null;
    }

    public static bool? GateShown(Player player, AreaTransitionObject transition)
    {
        if (transition.TeleportTo is null || State(player) is not { } state) return null;
        int floor = ForwardGate(state.Arenas, transition);
        return floor >= 0 ? Volatile.Read(ref state.Floor) > floor : null;
    }

    static Spawn[] PlanWave(Encounter state, Arena arena)
    {
        int floor = state.Floor, wave = state.Wave;
        if (wave == 2 + state.ExtraRows.Length && arena.BossMarker is { } boss)
            return [new(boss, 2610, MonsterRarity.Unique)];
        int[] rows = wave < 2 ? FloorRows[floor] : [state.ExtraRows[wave - 2]];
        var markers = wave < 2 ? arena.Basic : arena.Theme;
        int count = Math.Min(markers.Length, 5 + wave);
        List<Spawn> plan = [];
        for (int i = 0; i < count; i++)
            plan.Add(new(markers[i], rows[(wave + i) % rows.Length],
                i < wave / 2 ? MonsterRarity.Rare : i < wave + 1 ? MonsterRarity.Magic : MonsterRarity.Normal));
        plan.Add(new(arena.Theme[wave % arena.Theme.Length], 428, MonsterRarity.Rare));
        return [.. plan];
    }

    static async Task Tell(Player player, int row)
    {
        if (ClientTables.TableOrEmpty("ClientStrings").Row(row)?.Text("Text") is not { Length: > 0 } message) return;
        foreach (var member in CampaignBossHelpers.ActivePlayers(player))
            await Send(member, InstanceChat.ChatLine(message), null);
    }

    public static async Task Tick(Player player)
    {
        var instance = player.Instance;
        if (instance is null || State(player) is not { } state || !state.Gate.Wait(0)) return;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        try
        {
            if (!Current() || state.Floor >= state.Arenas.Length || player.PlayerLife == 0 || player.Paused) return;
            var arena = state.Arenas[state.Floor];
            if (state.Pending is null && !arena.Contains(player.Walk.Position(AreaTime(player)))) return;
            while (state.Visuals.Count < arena.Visuals.Length && Current())
            {
                var marker = arena.Visuals[state.Visuals.Count];
                uint id = player.TakeObjectId();
                var blob = new QuestObject(marker.X, marker.Y, SpawnerComponents, marker.Rotation, marker.Z,
                    TransitionState: 2).Blob();
                await SendWorldCreate(player, id, () =>
                {
                    state.Visuals.Add(id);
                    return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(marker.Type), blob);
                }, null, wake: true, awaitBirth: false);
                if (state.Visuals.Count == 0 || state.Visuals[^1] != id) return;
            }

            if (!Current()) return;
            if (state.Pending is null)
            {
                state.Pending = PlanWave(state, arena);
                await Tell(player, 4703);
                foreach (uint id in state.Visuals)
                    await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, StateComponent, 3), null);
            }

            int mapLevel = MapRunOf(player) is { Area.Level: > 0 } run
                ? run.Area.Level : ServerLevels.PlayedLevel(Area, player.Seed);
            byte level = (byte)Math.Clamp(mapLevel + state.Floor, 1, 100);
            var pending = state.Pending;
            while (state.NextSpawn < pending.Length && Current())
            {
                var spawn = pending[state.NextSpawn];
                var variety = Monsters.Find(spawn.Row.ToString());
                if (variety is not { Supported: true } && spawn.Rarity != MonsterRarity.Unique)
                    variety = Monsters.Find("7855");
                if (variety is not { Supported: true }) return;
                uint id = await SpawnMonster(player, variety, level, spawn.Rarity, spawn.Marker.X, spawn.Marker.Y,
                    log: false, ownedCurrent: Current, owned: (_, monster) => monster.Aggro = true);
                if (id == 0) return;
                state.Monsters.Add(id);
                state.NextSpawn++;
            }
            if (!Current() || state.Monsters.Any(id => IsAlive(player, id))) return;
            state.Pending = null;
            state.Monsters.Clear();
            state.NextSpawn = 0;
            if (++state.Wave < 2 + state.ExtraRows.Length + (arena.BossMarker is null ? 0 : 1)) return;

            state.Wave = 0;
            Volatile.Write(ref state.Floor, state.Floor + 1);
            uint[] cleared = [.. state.Visuals];
            state.Visuals.Clear();
            foreach (uint id in cleared)
                await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, StateComponent, 4), null);
            foreach (var member in CampaignBossHelpers.ActivePlayers(player))
                await UpdateShownTransitions(member, "The Coward's Trial");
            await Tell(player, state.Floor == state.Arenas.Length ? 4705 : 4704);
        }
        finally
        {
            state.Gate.Release();
        }
    }

    static bool IsAlive(Player player, uint id) =>
        (player.Area.Monsters.TryGetValue(id, out var monster) || player.Area.DormantMonsters.TryGetValue(id, out monster))
        && MonsterLiving(monster);
}

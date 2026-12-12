using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

internal static class TwilightTemple
{
    internal const string Area = "MapWorldsMoonTempleUnique";
    const string Objects = "Metadata/Terrain/EndGame/MapCelestialSchism/Objects/";
    const string Portal = "Metadata/QuestObjects/Piety/PietyArenaPortal1";
    static readonly string[] AmbushComponents = ["Positioned", "Transitionable", "BaseEvents", "Animated", "NPC", "StateMachine"];
    static readonly string[] DoorComponents = ["Positioned", "Transitionable", "BaseEvents", "Animated", "NPC"];
    static readonly string[] BossComponents = ["Positioned", "BaseEvents", "Transitionable", "Animated", "NPC"];
    static readonly Store<InstanceState, Encounter> Runs = new();

    internal sealed record Side(string Name, int BossRow, int Scout, int Caster, int Champion, int Herald, int Orb);
    internal static readonly Side Solaris = new("Solaris", 5668, 1400, 1326, 1407, 5687, 5680);
    internal static readonly Side Lunaris = new("Lunaris", 5644, 1397, 1329, 1412, 5663, 5656);
    internal static bool IsBoss(int row) => row == Solaris.BossRow || row == Lunaris.BossRow;

    internal sealed record Ambush(PlacedTileObject Trigger, PlacedTileObject[] Points);
    internal sealed record Wing(Side Side, Ambush[] Ambushes, PlacedTileObject Door, PlacedTileObject Boss,
        PlacedTileObject BossSpawn);

    sealed class Plate(PlacedTileObject point, string[] components, bool hasOwnModel = false)
    {
        public readonly PlacedTileObject Point = point;
        public readonly string[] Components = components;
        public readonly bool HasOwnModel = hasOwnModel;
        public uint Id;
        public bool Pressed;
    }

    sealed class Room(Ambush plan)
    {
        public readonly Plate Plate = new(plan.Trigger, AmbushComponents);
        public readonly PlacedTileObject[] Points = plan.Points;
        public readonly List<uint> Enemies = [];
        public uint Orb;
        public int Next;
        public bool Cleared;
    }

    sealed class Branch(Wing plan)
    {
        public readonly Side Side = plan.Side;
        public readonly Room[] Rooms = [.. plan.Ambushes.Select(ambush => new Room(ambush))];
        public readonly Plate Door = new(plan.Door, DoorComponents, hasOwnModel: true);
        public readonly Plate Boss = new(plan.Boss, BossComponents, hasOwnModel: true);
        public readonly PlacedTileObject BossSpawn = plan.BossSpawn;
        public uint BossId;
    }

    sealed class Encounter(Wing[] plan)
    {
        public readonly Branch[] Branches = [.. plan.Select(wing => new Branch(wing))];
        public readonly SemaphoreSlim Gate = new(1, 1);
        public int ChosenBoss;
    }

    internal static Wing[] Plan(IReadOnlyList<PlacedTileObject>? objects)
    {
        if (objects is null) return [];
        List<Wing> wings = [];
        foreach (var side in new[] { Solaris, Lunaris })
        {
            var triggers = objects.Where(o => Is(o, "AmbushTrigger" + side.Name) && o.SourceRoom is not null);
            var ambushes = triggers.Select(t => new Ambush(t, [.. objects.Where(o => o.SourceRoom == t.SourceRoom
                && o.Type.StartsWith(Objects + "AmbushSpawner" + side.Name, StringComparison.OrdinalIgnoreCase))])).ToArray();
            var door = objects.FirstOrDefault(o => Is(o, side.Name + "DoorTrigger"));
            var boss = objects.FirstOrDefault(o => Is(o, side.Name + "BossTrigger"));
            var spawn = objects.FirstOrDefault(o => o.SourceRoom == boss?.SourceRoom
                && Is(o, side.Name + "CelestialSpawnerUniqueMap"));
            if (ambushes.Length != 3 || ambushes.Any(a => a.Points.Length == 0) || door is null || boss is null || spawn is null)
                return [];
            wings.Add(new(side, ambushes, door, boss, spawn));
        }
        return [.. wings];
    }

    static bool Is(PlacedTileObject point, string name) => point.Type.Equals(Objects + name, StringComparison.OrdinalIgnoreCase);
    internal static int PortalBoss(AreaTransitionObject transition)
    {
        if (transition.TeleportTo is null) return 0;
        if (string.Equals(transition.SourceType, Portal, StringComparison.OrdinalIgnoreCase)) return Solaris.BossRow;
        if (string.Equals(transition.SourceType, Portal + "Blue", StringComparison.OrdinalIgnoreCase)) return Lunaris.BossRow;
        return 0;
    }

    static Encounter? State(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance) return null;
        if (Runs.TryGetValue(instance, out var existing)) return existing;
        return Plan(player.Layout.Level?.RoomObjects) is { Length: 2 } plan
            ? Runs.GetValue(instance, _ => new(plan)) : null;
    }

    public static bool? GateShown(Player player, AreaTransitionObject transition)
    {
        if (player.Layout.Id != Area) return null;
        int boss = PortalBoss(transition);
        if (boss == 0 || State(player) is not { } run) return null;
        return Volatile.Read(ref run.ChosenBoss) == boss;
    }

    internal static int SelectedBoss(Player player) => State(player) is { } run ? Volatile.Read(ref run.ChosenBoss) : 0;
    internal static bool UsesEncounter(Player player) => State(player) is not null;

    public static async Task Tick(Player player)
    {
        var instance = player.Instance;
        if (instance is null || State(player) is not { } run || player.PlayerLife == 0
            || player.Paused || InGracePeriod(player) || !run.Gate.Wait(0)) return;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        try
        {
            if (!Current()) return;
            var here = player.Walk.Position(AreaTime(player));
            int raw = MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.PlayedLevel(Area, player.Seed);
            byte level = (byte)Math.Clamp(raw, 1, 100);
            foreach (var branch in run.Branches)
            {
                foreach (var room in branch.Rooms)
                {
                    if (!Current()) return;
                    await Present(player, room.Plate);
                    if (Current() && room.Plate.Id != 0 && !room.Cleared && (room.Plate.Pressed || At(here, room.Plate.Point)))
                        await TickRoom(player, branch, room, level, Current);
                }

                if (!Current()) return;
                await Present(player, branch.Door);
                await Present(player, branch.Boss);
                if (Current() && branch.Door.Id != 0 && branch.Rooms.All(r => r.Cleared)
                    && run.ChosenBoss == 0 && At(here, branch.Door.Point))
                {
                    Volatile.Write(ref run.ChosenBoss, branch.Side.BossRow);
                    await Press(player, branch.Door);
                    foreach (var member in CampaignBossHelpers.ActivePlayers(player))
                        await UpdateShownTransitions(member, "The Twilight Temple");
                }

                if (Current() && branch.Boss.Id != 0 && run.ChosenBoss == branch.Side.BossRow && branch.BossId == 0
                    && (branch.Boss.Pressed || At(here, branch.Boss.Point)))
                {
                    await Press(player, branch.Boss);
                    branch.BossId = await Spawn(player, branch.Side.BossRow, branch.BossSpawn, MonsterRarity.Unique, level, Current);
                }
            }
        }
        finally
        {
            run.Gate.Release();
        }
    }

    static async Task TickRoom(Player player, Branch branch, Room room, byte level, Func<bool> current)
    {
        await Press(player, room.Plate);
        for (; room.Next < room.Points.Length && current(); room.Next++)
        {
            var marker = room.Points[room.Next];
            bool elite = Is(marker, "AmbushSpawner" + branch.Side.Name + "AxisElite");
            bool herald = Is(marker, "AmbushSpawner" + branch.Side.Name + "Guardian");
            int row = elite ? branch.Side.Champion : herald ? branch.Side.Herald : room.Next % 2 == 0 ? branch.Side.Scout : branch.Side.Caster;
            uint id = await Spawn(player, row, marker, elite || herald ? MonsterRarity.Unique : MonsterRarity.Normal, level, current);
            if (id == 0) return;
            room.Enemies.Add(id);
        }
        if (!current()) return;
        // The small room's celestial fights through its guards. End its visual with the last guard.
        if (room.Points.All(p => Is(p, "AmbushSpawner" + branch.Side.Name)))
        {
            if (room.Orb == 0)
                room.Orb = await Spawn(player, branch.Side.Orb, room.Plate.Point, MonsterRarity.Unique, level, current, scripted: true);
        }
        if (room.Enemies.Any(id => (player.Area.Monsters.TryGetValue(id, out var monster)
            || player.Area.DormantMonsters.TryGetValue(id, out monster)) && MonsterLiving(monster))) return;
        room.Cleared = true;
        if (room.Orb != 0) await CampaignBossHelpers.RetireMonsters(player, [room.Orb]);
    }

    static bool At((int X, int Y) here, PlacedTileObject plate) => Dist(here, (plate.X, plate.Y)) <= 8;

    static Task<uint> Spawn(Player player, int row, PlacedTileObject marker, MonsterRarity rarity, byte level,
        Func<bool> current, bool scripted = false)
    {
        if (!current() || Monsters.Find(row.ToString()) is not { Supported: true } variety) return Task.FromResult(0u);
        return SpawnMonster(player, variety, level, rarity, marker.X, marker.Y, log: false, scripted: scripted,
            ownedCurrent: current, owned: (_, monster) => { monster.Aggro = !scripted; monster.DamageImmune = scripted; });
    }

    static async Task Present(Player player, Plate plate)
    {
        if (plate.Id != 0) return;
        var at = plate.Point;
        uint id = player.TakeObjectId();
        var blob = new QuestObject(at.X, at.Y, plate.Components, at.Rotation, at.Z,
            Model: plate.HasOwnModel ? null : at.Model, TransitionState: 1)
        {
            StateMachine = ReferenceEquals(plate.Components, AmbushComponents) ? new([], 0) : null,
        }.Blob();
        await SendWorldCreate(player, id, () =>
        {
            plate.Id = id;
            return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(at.Type), blob);
        }, null, wake: true, awaitBirth: false);
    }

    static async Task Press(Player player, Plate plate)
    {
        if (plate.Pressed || plate.Id == 0) return;
        plate.Pressed = true;
        byte component = (byte)QuestObject.TransitionableIndex(plate.Components);
        await SendWorldRecord(player, plate.Id, InstanceEntities.TransitionableUpdate(plate.Id, component, 2), null);
    }
}

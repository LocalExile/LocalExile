using System.Text.Json;
using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

internal static class MaoKun
{
    internal const string Area = "MapWorldsShoreUnique";
    internal const string Boss = "Metadata/Monsters/Skeletons/SkeletonBossFairgravesTreasure";
    const string Crew = "Metadata/Monsters/Skeletons/SkeletonMeleeFairgravesCrewTreasureIsland";
    const string Path = "Metadata/Terrain/EndGame/MapTreasureIsland/Objects/";
    const string Fairgraves = Path + "FairgravesTreasureIsland";
    const string CrewMarker = Path + "SkeletonSpawnerTreasureIsland";
    const string StateKey = "MaoKun.state";
    const string SceneKey = "MaoKun/Fairgraves";
    static readonly string[] Components = ["Positioned", "BaseEvents", "Transitionable", "InteractionAction", "Animated", "MinimapIcon"];
    static readonly byte Transition = (byte)QuestObject.TransitionableIndex(Components);
    static readonly Store<InstanceState, Encounter> Encounters = new();
    const int Reach = 3;

    internal sealed record Room(PlacedTileObject Contact, PlacedTileObject[] Crew);
    sealed class Encounter(Room room)
    {
        public readonly Room Room = room;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint Contact;
        public bool Started;
        public int CrewSpawned;
        public uint Boss;
    }

    sealed record SavedState(uint Contact, bool Started, int CrewSpawned, uint Boss);

    internal static Room? FindRoom(IReadOnlyList<PlacedTileObject>? objects)
    {
        if (objects?.FirstOrDefault(o => o.Type.Equals(Fairgraves, StringComparison.OrdinalIgnoreCase)) is not { } contact)
            return null;
        var crew = objects.Where(o => o.SourceRoom == contact.SourceRoom
            && o.Type.Equals(CrewMarker, StringComparison.OrdinalIgnoreCase)).ToArray();
        return crew.Length > 0 ? new(contact, crew) : null;
    }

    static Encounter? GetEncounter(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance
            || FindRoom(player.Layout.Level?.RoomObjects) is not { } room) return null;
        return Encounters.GetValue(instance, inst =>
        {
            var encounter = new Encounter(room);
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
            if (saved is null) return;
            encounter.Contact = saved.Contact;
            encounter.Started = saved.Started;
            encounter.CrewSpawned = Math.Clamp(saved.CrewSpawned, 0, encounter.Room.Crew.Length);
            encounter.Boss = saved.Boss;
        }
        catch (JsonException) { }
    }

    static void Save(InstanceState instance, Encounter encounter)
    {
        instance.ContentState[StateKey] = JsonSerializer.Serialize(
            new SavedState(encounter.Contact, encounter.Started, encounter.CrewSpawned, encounter.Boss));
        if (encounter.Contact != 0)
            instance.World.SceneObjects[SceneKey] = (encounter.Contact, Fairgraves, FairgravesObject(encounter));
    }

    static QuestObject FairgravesObject(Encounter encounter)
    {
        var at = encounter.Room.Contact;
        return new QuestObject(at.X, at.Y, Components, at.Rotation, at.Z, TransitionState: encounter.Started ? (byte)3 : (byte)2)
        {
            InteractionFlags = encounter.Started ? (byte)0 : (byte)1,
        };
    }

    public static async Task Enter(Player player)
    {
        if (player.Instance is not { } instance || GetEncounter(player) is not { } encounter) return;
        await encounter.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(instance, player.Instance) || player.Closed || player.LeavingArea) return;
            if (encounter.Contact == 0)
            {
                uint id = player.TakeObjectId();
                var obj = FairgravesObject(encounter);
                await SendWorldCreate(player, id, () =>
                {
                    encounter.Contact = id;
                    Save(instance, encounter);
                    return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(Fairgraves), obj.Blob());
                }, null, wake: true, awaitBirth: false);
                return;
            }
            // Re-entering a cleared area after reload/instance empty: re-send the same Fairgraves entity in its saved state.
            if (!player.Area.Objects.Has(encounter.Contact) && !player.Area.Delta.HasCreateFor(encounter.Contact, player))
            {
                uint id = encounter.Contact;
                var obj = FairgravesObject(encounter);
                await SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(Fairgraves), obj.Blob()),
                    null, wake: true, awaitBirth: false);
            }
        }
        finally
        {
            encounter.Gate.Release();
        }
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || GetEncounter(player) is not { } encounter
            || encounter.Contact == 0 || encounter.Contact != use.TargetId)
            return false;
        if (encounter.Started || player.PlayerLife == 0) return true;
        var at = encounter.Room.Contact;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, Reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: encounter.Contact), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await encounter.Gate.WaitAsync();
        try
        {
            if (encounter.Started || !ReferenceEquals(player.Instance, instance) || player.PlayerLife == 0
                || player.Closed || player.LeavingArea || !PlayerActionCurrent(player, action)
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (at.X, at.Y), Reach))
                return true;
            encounter.Started = true;
            Save(instance, encounter);
            await SendWorldRecord(player, encounter.Contact,
                InstanceEntities.TransitionableUpdate(encounter.Contact, Transition, 3), null);
        }
        finally
        {
            encounter.Gate.Release();
        }
        return true;
    }

    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance || GetEncounter(player) is not { } encounter
            || !encounter.Started || encounter.Boss != 0 || player.PlayerLife == 0 || !encounter.Gate.Wait(0)) return;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        try
        {
            if (!Current() || encounter.Boss != 0 || Monsters.Find(Crew) is not { Supported: true } crew
                || Monsters.Find(Boss) is not { Supported: true } boss) return;

            byte level = (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level
                : ServerLevels.PlayedLevel(Area, player.Seed), 1, 100);
            var at = encounter.Room.Contact;
            while (encounter.CrewSpawned < encounter.Room.Crew.Length && Current())
            {
                var marker = encounter.Room.Crew[encounter.CrewSpawned];
                uint id = await SpawnMonster(player, crew, level, MonsterRarity.Normal, marker.X, marker.Y,
                    log: false, ownedCurrent: Current, owned: (_, monster) => monster.Aggro = true);
                if (id == 0) return;
                encounter.CrewSpawned++;
                Save(instance, encounter);
            }
            // Preserve access to the map's registered final boss after the room encounter is started.
            if (Current())
                await SpawnMonster(player, boss, level, MonsterRarity.Unique, at.X, at.Y,
                    log: false, ownedCurrent: Current, owned: (id, monster) =>
                    {
                        monster.Aggro = true;
                        encounter.Boss = id;
                        Save(instance, encounter);
                    });
        }
        finally
        {
            encounter.Gate.Release();
        }
    }
}

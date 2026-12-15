using System.Text.Json;
using GameServer.Core;
using GameServer.Modding;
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
    const int ChestCount = 8;
    const string BootyChest = "Metadata/Chests/BootyChest";
    const string ChestModel = "Metadata/Chests/QuestChests/Fairgraves/shipchest.ao";
    static readonly string[] ChestComponents =
        ["Positioned", "BaseEvents", "Animated", "Chest", "Stats", "ObjectMagicProperties", "InteractionAction"];

    sealed record Treasure(uint Id, int X, int Y)
    {
        public bool Opened { get; set; }
        public double Due { get; set; }
        public uint Ghost { get; set; }
        public double Expires { get; set; }
    }

    internal sealed record Room(PlacedTileObject Contact, PlacedTileObject[] Crew);
    sealed class Encounter(Room room)
    {
        public readonly Room Room = room;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint Contact;
        public bool Started;
        public int CrewSpawned;
        public uint Boss;
        public Treasure[] Chests = [];
        public uint LastChest;
        public int Guards;
    }

    sealed record SavedState(uint Contact, bool Started, int CrewSpawned, uint Boss,
        Treasure[]? Chests = null, uint LastChest = 0, int Guards = 0);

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
        if (player.Layout.Id != Area || player.Instance is not { } instance) return null;
        if (Encounters.TryGetValue(instance, out var existing)) return existing;
        if (FindRoom(player.Layout.Level?.RoomObjects) is not { } room) return null;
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
            encounter.Chests = saved.Chests ?? [];
            encounter.LastChest = saved.LastChest;
            encounter.Guards = saved.Guards;
        }
        catch (JsonException) { }
    }

    static void Save(InstanceState instance, Encounter encounter)
    {
        instance.ContentState[StateKey] = JsonSerializer.Serialize(
            new SavedState(encounter.Contact, encounter.Started, encounter.CrewSpawned, encounter.Boss,
                encounter.Chests, encounter.LastChest, encounter.Guards));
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
            foreach (var chest in encounter.Chests)
            {
                if (chest.Ghost != 0 && player.Area.Monsters.TryGetValue(chest.Ghost, out var ghost)) ArmGhost(ghost);
                await PresentChest(player, chest);
                if (!ReferenceEquals(instance, player.Instance) || player.Closed || player.LeavingArea) return;
            }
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

    static async Task PresentChest(Player player, Treasure chest)
    {
        if (player.Area.Objects.Has(chest.Id) || player.Area.Delta.HasCreateFor(chest.Id, player)) return;
        var obj = new QuestObject(chest.X, chest.Y, ChestComponents, Model: ChestModel, Opened: chest.Opened)
            { InteractionFlags = chest.Opened ? (byte)0 : (byte)1 };
        await SendWorldCreate(player, chest.Id,
            () => InstanceEntities.CreateObject(chest.Id, InstanceEntities.ObjectTypeHash(BootyChest), obj.Blob()),
            $"Mao Kun Booty Chest 0x{chest.Id:x} at ({chest.X}, {chest.Y})", wake: true, awaitBirth: false);
    }

    static async Task OpenChest(Player player, InstanceState instance, Encounter encounter, Treasure chest)
    {
        chest.Opened = true;
        RecordOpenedChest(player);
        if (encounter.Chests.All(c => c.Opened)) encounter.LastChest = chest.Id;
        else chest.Due = AreaTime(player) + 2;
        Save(instance, encounter);

        List<(uint Id, WorldItemObject Item)> placed = [];
        if (GameEvents.AllowsLoot(player) && Environment.GetEnvironmentVariable("Game_DROPS") != "0")
        {
            int level = Level(player);
            var rng = AreaRng(player);
            var league = LeagueFor(player);
            var context = DropContext.Container(areaId: Area, leagueId: league.Id, hardMode: league.HardMode);
            var scale = ContainerLoot.Of(player, areaLevel: level, at: (chest.X, chest.Y));
            List<ItemDrops.Drop> drops = [];
            // Estimated base roll, scaled as a currency container.
            int count = (int)Math.Floor(scale.GoldQuantity + rng.NextDouble());
            for (int i = 0; i < count; i++)
                if (DropsFor(player).CurrencyDrop(level, rng, weights: null, context: context) is { } drop) drops.Add(drop);
            GameEvents.RunChestDrops(player, "chest", BootyChest, drops);
            foreach (var drop in ItemDrops.Stacked(drops))
            {
                var at = player.Layout.Near((chest.X, chest.Y));
                var item = new WorldItemObject(at.X, at.Y, drop.Item);
                placed.Add((instance.Ground.Add(item, player), item));
            }
        }
        await ChestAnimations.Open(player, chest.Id);
        if (placed.Count > 0)
            await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds, async viewer =>
            {
                foreach (var (id, item) in placed)
                    await SendGroundItem(viewer, id, item, "Mao Kun Booty Chest drop", justDropped: true);
            });
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || GetEncounter(player) is not { } encounter || encounter.Contact == 0)
            return false;
        var chest = encounter.Chests.FirstOrDefault(c => c.Id == use.TargetId);
        if (chest is null && encounter.Contact != use.TargetId) return false;
        bool Used() => chest?.Opened ?? encounter.Started;
        if (Used() || player.PlayerLife == 0) return true;
        int x = chest?.X ?? encounter.Room.Contact.X, y = chest?.Y ?? encounter.Room.Contact.Y;
        if (!TryBeginObjectWalk(player, requestedAt, x, y, Reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, x, y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: use.TargetId), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await encounter.Gate.WaitAsync();
        try
        {
            if (Used() || !ReferenceEquals(player.Instance, instance) || player.PlayerLife == 0
                || player.Closed || player.LeavingArea || !PlayerActionCurrent(player, action)
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (x, y), Reach))
                return true;
            if (chest is not null)
            {
                await OpenChest(player, instance, encounter, chest);
                return true;
            }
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

    static byte Level(Player player) => (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level
        : ServerLevels.PlayedLevel(Area, player.Seed), 1, 100);

    static void ArmGhost(SpawnedMonster ghost)
    {
        ghost.NoRewards = true;
        ghost.OnNonLethalZero = static m => m.DamageImmune = true;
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

            byte level = Level(player);
            if (encounter.Chests.Length == 0)
            {
                var spots = MapStrongboxes.Positions(player.Layout, player.Seed, ChestCount, preferAmbushPoints: false,
                    avoid: [(encounter.Room.Contact.X, encounter.Room.Contact.Y)]).ToList();
                // A sparse layout must not promote an earlier chest to the final encounter.
                foreach (var marker in encounter.Room.Crew)
                {
                    if (spots.Count == ChestCount) break;
                    var spot = player.Layout.Validated((marker.X, marker.Y));
                    if (!spots.Contains(spot)) spots.Add(spot);
                }
                if (spots.Count != ChestCount) return;
                encounter.Chests = [.. spots.Select(p => new Treasure(instance.World.TakeObjectId(), p.X, p.Y))];
                Save(instance, encounter);
                foreach (var chest in encounter.Chests)
                {
                    if (!Current()) return;
                    await PresentChest(player, chest);
                }
                if (!ReferenceEquals(instance, player.Instance) || player.Closed || player.LeavingArea) return;
            }
            while (encounter.CrewSpawned < encounter.Room.Crew.Length && Current())
            {
                var marker = encounter.Room.Crew[encounter.CrewSpawned];
                uint id = await SpawnMonster(player, crew, level, MonsterRarity.Normal, marker.X, marker.Y,
                    log: false, ownedCurrent: Current, owned: (_, monster) => monster.Aggro = true);
                if (id == 0) return;
                encounter.CrewSpawned++;
                Save(instance, encounter);
            }
            double now = AreaTime(player);
            foreach (var chest in encounter.Chests)
            {
                if (!Current()) return;
                if (chest.Ghost != 0 && (encounter.LastChest != 0 || now >= chest.Expires
                    || player.Area.Monsters.TryGetValue(chest.Ghost, out var ghost) && ghost.Life <= 1))
                {
                    await CampaignBossHelpers.RetireMonsters(player, [chest.Ghost]);
                    chest.Ghost = 0;
                    Save(instance, encounter);
                }
                if (encounter.LastChest != 0 || chest.Due <= 0 || now < chest.Due) continue;
                // FairgravesThrownWeaponMapBoss, the first of the map boss's four GrantedEffects.
                var kit = BossKits.KitFromEffects(player, boss, level, [2874]);
                await SpawnMonster(player, boss, level, MonsterRarity.Unique, chest.X, chest.Y, ownedKit: kit,
                    log: false, ownedCurrent: Current, owned: (id, monster) =>
                    {
                        ArmGhost(monster);
                        monster.Aggro = true;
                        chest.Ghost = id;
                        chest.Due = 0;
                        chest.Expires = now + 15;
                        Save(instance, encounter);
                    });
            }
            if (encounter.LastChest == 0 || !Current()) return;
            var last = encounter.Chests.First(c => c.Id == encounter.LastChest);
            while (encounter.Guards < encounter.Room.Crew.Length && Current())
            {
                double angle = Math.Tau * encounter.Guards / encounter.Room.Crew.Length;
                var spot = player.Layout.Validated((last.X + (int)Math.Round(18 * Math.Cos(angle)),
                    last.Y + (int)Math.Round(18 * Math.Sin(angle))));
                uint guard = await SpawnMonster(player, crew, level, MonsterRarity.Normal, spot.X, spot.Y,
                    log: false, ownedCurrent: Current, owned: (_, monster) => monster.Aggro = true);
                if (guard == 0) return;
                encounter.Guards++;
                Save(instance, encounter);
            }
            if (Current())
                await SpawnMonster(player, boss, level, MonsterRarity.Unique, last.X, last.Y,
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

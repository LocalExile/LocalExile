using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using static Game;
using static Program;

internal static class VinktarSquare
{
    internal const string Area = "MapWorldsCourtyardUnique";
    internal const int AvatarRow = 4315;
    const string IronGate = "Metadata/Terrain/EndGame/MapVinktarSquare/Objects/IronGateVinktarSquare";
    internal const string StaffHolder = "Metadata/MiscellaneousObjects/VinktarSquareBossSpawner";
    const string GuardPrefix = "Metadata/Monsters/VinktarBosses/VinktarSquareBoss";
    const int FirstGuard = 2801;
    const int AllGuardians = 15;
    const string GuardState = "vinktar.guardians";
    const string AvatarState = "vinktar.avatar";
    const string FixtureState = "vinktar.fixtures";
    const string GateSceneKey = "VinktarSquare/Gate";
    const string HolderSceneKey = "VinktarSquare/Holder";
    static readonly Store<InstanceState, Encounter> Runs = new();

    sealed record SavedFixtures(uint GateId, bool GateOpen, uint HolderId, bool HolderOpen);

    internal sealed record Guardian(int Row, AreaPopulation.RoomPoint Point);
    internal sealed record Layout(PlacedTileObject Gate, PlacedTileObject Holder, PlacedExit Entry, Guardian[] Guards);

    sealed class Fixture(PlacedTileObject at, QuestObjectTypes.Info type)
    {
        public readonly PlacedTileObject At = at;
        public readonly QuestObjectTypes.Info Type = type;
        public uint Id;
        public bool Open;
    }

    sealed class Encounter(Fixture gate, Fixture holder, PlacedExit entry)
    {
        public readonly SemaphoreSlim Sync = new(1, 1);
        public readonly Fixture Gate = gate;
        public readonly Fixture Holder = holder;
        public readonly PlacedExit Entry = entry;
    }

    internal static bool IsGuardian(int row) => row is >= FirstGuard and < FirstGuard + 4;
    internal static bool GuardiansCleared(int mask) => mask == AllGuardians;
    internal static int RecordGuardian(int mask, int row) => IsGuardian(row) ? mask | (1 << (row - FirstGuard)) : mask;

    // Vinktar's arena arch and iron gate can use bare graph slots. The iron gate is a separate
    // blockage/interaction object, so it cannot be serialized as the local area transition.
    internal static void AddTelepads(TerrainCache files, GenerationResult result, List<PlacedExit> exits)
    {
        var rooms = AreaExits.Rooms(files, result.Records.SelectMany(r => r.Rooms));
        var pads = (from room in rooms
                    from desc in room.Descriptions
                    where desc.IsTelepad && room.SlotOf(desc) is not null
                    select (desc.Number, Point: room.SlotOf(desc)!)).Distinct().ToLookup(x => x.Number);
        foreach (var room in rooms)
            foreach (var desc in room.Descriptions.Where(d => d.Kind == ExitKind.Teleport && d.Number is 1 or 2))
            {
                if (exits.Any(e => e.Kind == ExitKind.Teleport && e.Number == desc.Number && e.Target.HasValue)
                    || room.SlotOf(desc) is not { } at) continue;
                var target = pads[desc.Number].Select(p => p.Point).FirstOrDefault();
                if (target is null) continue;
                var obj = new PlacedTileObject(GameServer.Core.Protocol.Instance.AreaTransitionObject.MetadataPath,
                    "", at.X, at.Y, 0, float.NaN);
                exits.Add(new PlacedExit(obj, desc.Kind, desc.Number, desc.Enabled, desc.Label,
                    (target.X, target.Y), room.Name, "named Vinktar telepad"));
            }
    }

    internal static Layout? Plan(ServerLevels.Level? level)
    {
        if (level is null) return null;
        var gate = level.TileQuestObjects.FirstOrDefault(p => p.Type.Equals(IronGate, StringComparison.OrdinalIgnoreCase));
        var holder = level.TileQuestObjects.FirstOrDefault(p => p.Type.Equals(StaffHolder, StringComparison.OrdinalIgnoreCase));
        var entry = level.Exits.FirstOrDefault(e => e.Kind == ExitKind.Teleport && e.Number == 2 && e.Target.HasValue);
        var exit = level.Exits.FirstOrDefault(e => e.Kind == ExitKind.Teleport && e.Number == 1 && e.Target.HasValue);
        if (gate is null || holder is null || entry is null || exit is null) return null;
        var (_, points) = AreaPopulation.LayoutRoomPoints(level.Records);
        var guards = new List<Guardian>(4);
        for (int i = 0; i < 4; i++)
        {
            string id = GuardPrefix + (i + 1);
            var point = points.FirstOrDefault(p => p.Point.Name.Equals(id, StringComparison.OrdinalIgnoreCase)).Point;
            if (point is null) return null;
            guards.Add(new(FirstGuard + i, point));
        }
        return new(gate, holder, entry, [.. guards]);
    }

    internal static QuestObjectTypes.Info? ObjectType(string type) => QuestObjectTypes.Find(type) ?? (type switch
    {
        IronGate => new(type, ["Positioned", "BaseEvents", "Animated", "InteractionAction", "Transitionable", "TriggerableBlockage"],
            3, 3, false, "Metadata/Terrain/Doodads/EndGame/VinktarSquare/Gate.ao"),
        StaffHolder => new(type, ["Positioned", "BaseEvents", "Animated", "Transitionable", "TriggerableBlockage", "InteractionAction"],
            3, 3, false, "Metadata/Terrain/RuinedCity/Features/staff_holder_v03_01_staffShatter_open_animation.ao"),
        _ => null,
    });

    static Encounter? State(Player player, InstanceState instance)
    {
        if (player.Layout.Id != Area) return null;
        if (Runs.TryGetValue(instance, out var run)) return run;
        if (Plan(player.Layout.Level) is not { } plan
            || ObjectType(plan.Gate.Type) is not { } gate || !QuestObject.CanSerialize(gate.Components)
            || ObjectType(plan.Holder.Type) is not { } holder || !QuestObject.CanSerialize(holder.Components)
            || QuestObject.TransitionableIndex(gate.Components) < 0 || QuestObject.TransitionableIndex(holder.Components) < 0)
            return null;
        return Runs.GetValue(instance, inst =>
        {
            var encounter = new Encounter(new(plan.Gate, gate), new(plan.Holder, holder), plan.Entry);
            Hydrate(inst, encounter);
            return encounter;
        });
    }

    static void Hydrate(InstanceState instance, Encounter run)
    {
        if (!instance.ContentState.TryGetValue(FixtureState, out var json)) return;
        try
        {
            if (JsonSerializer.Deserialize<SavedFixtures>(json) is not { } saved) return;
            run.Gate.Id = saved.GateId;
            run.Gate.Open = saved.GateOpen;
            run.Holder.Id = saved.HolderId;
            run.Holder.Open = saved.HolderOpen;
        }
        catch (JsonException) { }
    }

    static void SaveFixtures(InstanceState instance, Encounter run)
    {
        instance.ContentState[FixtureState] = JsonSerializer.Serialize(
            new SavedFixtures(run.Gate.Id, run.Gate.Open, run.Holder.Id, run.Holder.Open));
        if (run.Gate.Id != 0)
            instance.World.SceneObjects[GateSceneKey] = (run.Gate.Id, run.Gate.At.Type, FixtureObject(run.Gate, run.Gate.Open));
        if (run.Holder.Id != 0)
            instance.World.SceneObjects[HolderSceneKey] = (run.Holder.Id, run.Holder.At.Type, FixtureObject(run.Holder, run.Holder.Open));
    }

    static QuestObject FixtureObject(Fixture fixture, bool open)
    {
        var at = fixture.At;
        int stage = open ? fixture.Type.States : 1;
        return new QuestObject(at.X, at.Y, fixture.Type.Components, at.Rotation, at.Z,
            Model: fixture.Type.OwnModel ? null : at.Model, TransitionState: (byte)stage, Blocked: !open)
        {
            InteractionFlags = !open && fixture.Type.Components.Contains("InteractionAction") ? (byte)1 : (byte)0,
            Scale = at.Scale,
        };
    }

    static int Guardians(InstanceState instance) =>
        instance.ContentState.TryGetValue(GuardState, out var value) && int.TryParse(value, out int count) ? count : 0;

    static bool Current(Player player, InstanceState instance) =>
        ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;

    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance || !player.Connection.PlayerSent || !Current(player, instance)
            || State(player, instance) is not { } run || !run.Sync.Wait(0)) return;
        try
        {
            bool clear = GuardiansCleared(Guardians(instance));
            await Present(player, instance, run, run.Gate, clear);
            await Present(player, instance, run, run.Holder, instance.ContentState.ContainsKey(AvatarState));
        }
        finally { run.Sync.Release(); }
    }

    public static async Task Kill(MonsterKill kill)
    {
        if (kill.Player.Layout.Id != Area || kill.Monster.Rarity != MonsterRarity.Unique
            || Monsters.Find(kill.Monster.VarietyId) is not { } variety || !IsGuardian(variety.Row)
            || kill.Player.Instance is not { } instance || State(kill.Player, instance) is not { } run) return;
        await run.Sync.WaitAsync();
        try
        {
            int mask = RecordGuardian(Guardians(instance), variety.Row);
            instance.ContentState[GuardState] = mask.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (GuardiansCleared(mask) && Current(kill.Player, instance))
                await Present(kill.Player, instance, run, run.Gate, true);
        }
        finally { run.Sync.Release(); }
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || use.TargetId == 0 || State(player, instance) is not { } run) return false;
        var entry = run.Entry.Object;
        var (_, gate) = player.Layout.AreaTransitions.FirstOrDefault(p => p.Id == use.TargetId);
        if (gate?.TeleportTo is not null && gate.GridX == entry.X && gate.GridY == entry.Y)
            return !GuardiansCleared(Guardians(instance));
        if (use.TargetId == run.Gate.Id) return true;
        if (use.TargetId != run.Holder.Id) return false;
        var holder = run.Holder;
        if (!GuardiansCleared(Guardians(instance)) || instance.ContentState.ContainsKey(AvatarState) || player.PlayerLife == 0
            || !TryBeginObjectWalk(player, requestedAt, holder.At.X, holder.At.Y, holder.Type.Size, out var walk)) return true;

        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y,
                holder.At.X, holder.At.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: holder.Id),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);

        await run.Sync.WaitAsync();
        try
        {
            bool CanSpawn() => Current(player, instance) && player.PlayerLife > 0 && PlayerActionCurrent(player, action);
            if (!CanSpawn() || instance.ContentState.ContainsKey(AvatarState)
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (holder.At.X, holder.At.Y), holder.Type.Size)
                || Monsters.Find(AvatarRow.ToString()) is not { Supported: true } avatar) return true;
            var at = player.Layout.Near((holder.At.X, holder.At.Y));
            byte level = (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level
                : ServerLevels.PlayedLevel(Area, player.Seed), 1, 100);
            uint id = await SpawnMonster(player, avatar, level, MonsterRarity.Unique, at.X, at.Y, log: false,
                rotation: holder.At.Rotation, unrisen: false, ownedCurrent: CanSpawn);
            if (id != 0)
            {
                instance.ContentState[AvatarState] = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (Current(player, instance)) await Present(player, instance, run, holder, true);
            }
            return true;
        }
        finally
        {
            run.Sync.Release();
            if (Current(player, instance))
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                    still: () => PlayerActionCurrent(player, action));
        }
    }

    static async Task Present(Player player, InstanceState instance, Encounter run, Fixture fixture, bool open)
    {
        int stage = open ? fixture.Type.States : 1;
        if (fixture.Id == 0)
        {
            var at = fixture.At;
            uint id = player.TakeObjectId();
            var shape = FixtureObject(fixture, open);
            await SendWorldCreate(player, id, () =>
            {
                fixture.Id = id;
                fixture.Open = open;
                SaveFixtures(instance, run);
                return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(at.Type), shape.Blob());
            }, null, wake: true, awaitBirth: false);
        }
        else if (!player.Area.Objects.Has(fixture.Id) && !player.Area.Delta.HasCreateFor(fixture.Id, player))
        {
            uint id = fixture.Id;
            var shape = FixtureObject(fixture, open);
            await SendWorldCreate(player, id, () =>
            {
                fixture.Open = open;
                SaveFixtures(instance, run);
                return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(fixture.At.Type), shape.Blob());
            }, null, wake: true, awaitBirth: false);
        }
        else if (fixture.Open != open)
        {
            byte component = (byte)QuestObject.TransitionableIndex(fixture.Type.Components);
            if (open && stage > 2)
                await SendWorldRecord(player, fixture.Id, InstanceEntities.TransitionableUpdate(fixture.Id, component, 2), null);
            if (!Current(player, instance)) return;
            await SendWorldRecord(player, fixture.Id, InstanceEntities.TransitionableUpdate(fixture.Id, component, (byte)stage), null);
            if (!Current(player, instance)) return;
            await SendWorldRecord(player, fixture.Id, InstanceEntities.BlockageUpdate(fixture.Id, !open), null);
            if (!Current(player, instance)) return;
            fixture.Open = open;
            SaveFixtures(instance, run);
        }
    }
}

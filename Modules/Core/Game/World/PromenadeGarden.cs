using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>Act 8's Twilight's End garden. The temple plates and reward belong to a character,
/// even when the door and its paired area transitions are shared by the instance.</summary>
internal static class PromenadeGarden
{
    public const string Area = "2_8_3", Door = "Metadata/Terrain/Act8/Area3/Objects/GoldenDoor";
    public const string Chest = "Metadata/Chests/QuestChests/ProminadeGardenChest";
    public const string Complete = "HiddenSolarisLunarisComplete";
    const string Sun = "HiddenSolarisButton", Moon = "HiddenLunarisButton";
    const string DoorHint = "HiddenSolarisLunarisDoorHint";
    sealed record Plate(string Type, string Flag, string Hint, IReadOnlyList<string> Components,
        StateMachineData State, byte StateIndex, int Radius);

    static readonly Dictionary<string, Plate> Temples = new();
    static readonly Dictionary<string, string> Hints = new();

    public static void LoadGameData()
    {
        var shared = ObjectTypes.SharedStates();
        Temples.Clear();
        // Each temple houses the other sister's plate.
        Register("2_8_7_1_", "SolarisSecretPlate", Sun, "HiddenSolarisHint");
        Register("2_8_12_1", "LunarisSecretPlate", Moon, "HiddenLunarisHint");
        Hints.Clear();
        foreach (var row in ClientTables.TableOrEmpty("ClientStrings"))
            if (row.Text("Id") is string key && key is DoorHint or "HiddenSolarisHint" or "HiddenLunarisHint"
                && row.Text("Text") is { Length: > 0 } text)
            {
                int start = text.IndexOf('{');
                Hints[key] = text.StartsWith("<rgb(", StringComparison.Ordinal) && start >= 0 && text.EndsWith('}')
                    ? text[(start + 1)..^1] : text;
            }

        void Register(string area, string name, string flag, string hint)
        {
            string type = "Metadata/QuestObjects/Act8/" + name;
            var (found, row) = ObjectTypes.All().FirstOrDefault(t => t.Type == type);
            if (found is null || ObjectTypes.StateMachine(row, shared) is not { } state) return;
            var parts = ObjectTypes.Components(row);
            int index = parts.ToList().IndexOf("StateMachine");
            if (index < 0 || !QuestObject.CanSerialize(parts, haveStateMachine: true)) return;
            int radius = int.TryParse(row.TextOrNull("positioned_object_size"), out int size) ? size : 8;
            Temples[area] = new(type, flag, hint, parts, state, (byte)index, radius);
        }
    }

    public static bool Unlocked(Player player) =>
        player.Character.HasQuestFlag(Sun) && player.Character.HasQuestFlag(Moon);

    // In both garden.arm variants only the outside telepad is beside the GoldenDoor.
    // Never gate the return pad or an exit to another area.
    public static bool Entrance(AreaLayout layout, AreaTransitionObject gate) =>
        layout.Id == Area && gate.TeleportTo.HasValue && gate.DestinationHash16 == layout.Hash
        && layout.Level?.RoomObjects.Any(o => o.Type == Door
            && Math.Abs(o.X - gate.GridX) <= 5 && Math.Abs(o.Y - gate.GridY) <= 5) == true;

    public static Task Locked(Player player) => Hint(player, DoorHint);

    static Task Hint(Player player, string key) => Hints.TryGetValue(key, out var message)
        ? Send(player, InstanceChat.ChatLine(message), $"Twilight's End: {key}") : Task.CompletedTask;

    // Reload clears the module's lookup tables, but the live instance and its object ids survive.
    // A concurrent entry already holding the gate will bind the plan itself.
    internal static void RestorePlan<T>(Player player, string key, SemaphoreSlim gate, ref List<T>? current,
        Dictionary<uint, bool> shown, Func<T, uint> idOf, Action<List<T>> bind)
    {
        if (current is not null || !player.Instance.ContentState.TryGetValue(key, out var saved) || !gate.Wait(0)) return;
        try
        {
            if (current is not null || System.Text.Json.JsonSerializer.Deserialize<List<T>>(saved) is not { } plan) return;
            foreach (var obj in plan)
            {
                uint id = idOf(obj);
                if (player.Area.Objects.Has(id)) shown[id] = true;
            }
            bind(plan);
        }
        finally { gate.Release(); }
    }

    public static Func<Player, double, Task>? ForArea(Player player)
    {
        if (player.Layout.Id == Area)
        {
            CampaignDoors.RestorePromenade(player);
            CampaignChests.RestorePromenade(player);
            return null;
        }
        if (!Temples.TryGetValue(player.Layout.Id, out var plate)
            || player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == plate.Type) is not { } at)
            return null;
        uint id = 0;
        bool active = false;
        return Tick;

        Task Tick(Player p, double _)
        {
            if (active || p.Closed || p.LeavingArea || !p.Connection.PlayerSent) return Task.CompletedTask;
            if (id == 0)
            {
                id = uint.Parse(p.Instance.ContentState.GetOrAdd("Promenade/plate",
                    static (_, world) => world.TakeObjectId().ToString(), p.Instance.World));
                active = p.Character.HasQuestFlag(plate.Flag);
                if (p.Connection.WorldOutput.Has(id) || p.Area.Delta.ViewerOf(id, p) is not null)
                    return Task.CompletedTask;
                var obj = new QuestObject(at.X, at.Y, plate.Components, at.Rotation, float.IsNaN(at.Z) ? null : at.Z)
                    { StateMachine = plate.State.Set("active", active ? 1 : 0) };
                return Private(p, () => SendWorldCreate(p, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(plate.Type), obj.Blob()),
                    $"Twilight's End: {plate.Type} at ({at.X}, {at.Y}), active={active}", wake: true, awaitBirth: false));
            }
            if (p.PlayerLife == 0) return Task.CompletedTask;
            var pos = p.Walk.Position(AreaTime(p));
            int dx = pos.X - at.X, dy = pos.Y - at.Y;
            return dx * dx + dy * dy <= plate.Radius * plate.Radius ? Press(p) : Task.CompletedTask;
        }

        async Task Press(Player p)
        {
            await p.Character.QuestGate.WaitAsync();
            try
            {
                if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || HardcoreProgressBlocked(p)) return;
                await SetQuestFlagsHeld(p, [plate.Flag]);
            }
            finally { p.Character.QuestGate.Release(); }
            if (!p.Character.HasQuestFlag(plate.Flag) || p.Closed || p.LeavingArea) return;
            active = true;
            await Private(p, () => SendWorldRecord(p, id,
                InstanceEntities.StateMachineUpdate(id, plate.StateIndex, plate.State.Set("active", 1)),
                $"Twilight's End: pressed {plate.Type}"));
            await Hint(p, plate.Hint);
        }
    }
}

using GameServer.Core;
using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    // Argus, Izaro's gargoyle: the day's layout gives a room the LabyrinthSecrets row "Argus" (secret_minotaur, Merciless
    // and Eternal). Entering that room raises him (MonsterVarieties GargoyleBoss, the Chateau boss's kin) once per
    // instance, unique, at the area's level, in the middle of his secret_minotaur room; he drops a
    // Treasure Key for Izaro's Treasure.
    const string ArgusSecret = "Argus";
    const string ArgusRoom = "secret_minotaur";
    const string ArgusVariety = "Metadata/Monsters/GargoyleBoss/GargoyleBoss";

    static readonly RuleTable<InstanceState, object> ArgusRaised = new();

    static bool RoomHasSecret(Player player, string secret)
    {
        if (LabyrinthDay.NodeFor(player.Layout.Id, player.Seed) is not { } key || !ClientTables.Has("LabyrinthSecrets")) return false;
        LabyrinthDay.Day day;
        try { day = LabyrinthDay.For(key.Seed, key.Difficulty); }
        catch (Exception) { return false; }
        if (day.Layout.Nodes.FirstOrDefault(n => n.Row == key.Row) is not { } node) return false;
        var secrets = ClientTables.Table("LabyrinthSecrets");
        bool Is(int row) => row >= 0 && row < secrets.Count && secrets[row].Text("Id") == secret;
        return Is(node.Secret1) || Is(node.Secret2);
    }

    internal static async Task SpawnArgus(Player player)
    {
        if (LabyrinthDay.DifficultyOf(player.Layout.Id) is null || LabyrinthDay.IsChamber(player.Layout.Id)
            || player.Instance is not { } instance || !RoomHasSecret(player, ArgusSecret)) return;
        lock (ArgusRaised)
        {
            if (ArgusRaised.TryGetValue(instance, out _)) return;
            ArgusRaised.AddOrUpdate(instance, new object());
        }
        if (Monsters.Find(ArgusVariety) is not { Supported: true } variety)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Argus: no {ArgusVariety} variety");
            return;
        }
        if (ArgusRoomCentre(player.Layout) is not { } centre)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Argus: no {ArgusRoom} room placed in {player.Layout.Id}");
            return;
        }
        var (x, y) = player.Layout.Near(centre);
        byte level = (byte)Math.Clamp(LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed), 1, 100);
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Unique, x, y, placement: MonsterPlacement.Established);
        Console.WriteLine($"[gateway] {player.Connection.Remote} Argus 0x{id:x} raised at ({x}, {y}), level {level}");
    }

    // His lair is the secret_minotaur room the layout placed: he stands in its middle (a quarter-turned room swaps its sides).
    static (int X, int Y)? ArgusRoomCentre(AreaLayout layout)
    {
        if (layout.Level?.Rooms.FirstOrDefault(r => r.Path.Contains(ArgusRoom, StringComparison.OrdinalIgnoreCase)) is not { } room)
            return null;
        bool turned = (room.Code & 1) == 1;
        return (room.X + (turned ? room.Height : room.Width) / 2, room.Y + (turned ? room.Width : room.Height) / 2);
    }

    const string ArgusKeyDropped = "labyrinth.argusTreasureKey";

    // Every kill of Argus (by the player, a minion, a totem, a trap or a mine) drops his one Treasure Key: GameEvents.Kill
    // fires for all of them, and the instance claim keeps a Gravebind party member's shared kill from dropping another.
    internal static void ArgusKilled(KillContext kill)
    {
        if (kill.VarietyId != ArgusVariety || kill.CreditedByGravebind || LabyrinthDay.DifficultyOf(kill.Player.Layout.Id) is null
            || kill.Player.Instance is not { } instance || !instance.SetState(ArgusKeyDropped)) return;
        var player = kill.Player;
        var at = kill.At;
        kill.Later(() => LiveAreaPlayer(player, instance) is { } live
            ? DropTreasureKeysAt(live, at, 1, "Argus drops a Treasure Key")
            : Task.CompletedTask);
    }
}

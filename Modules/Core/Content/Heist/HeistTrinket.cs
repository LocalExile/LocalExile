using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

/// <summary>The Catch is an unlock for the individual character. An earlier visitor
/// touching the sculpture must not remove another party member's interaction.</summary>
static partial class HeistTrinket
{
    const string Flag = "HeistTrinketSlotUnlocked";
    const string Path = "Metadata/Terrain/Leagues/Heist/Objects/Level/LuckTrinket";
    const string Model = "Metadata/Terrain/Leagues/Heist/Mines/Tiles/Feature/LuckTrinket_01_Trinket.ao";
    static readonly string[] Parts = ["Positioned", "InteractionAction", "Transitionable", "BaseEvents", "MinimapIcon", "Animated"];

    // Marker-only vaults never register the feature tile's object type. In that
    // case use the client's labelled interaction for a local gate, with the
    // sculpture's own model and ClientStrings label. No travel is registered.
    static readonly Lazy<uint> Label = new(() => ClientTables.Table("ClientStrings")
        .Single(r => r.Text("Id") == "ObjectDisplayTextHeistTrinketUnlock").UInt("HASH32"));

    static PlacedTileObject? Tile(Player p, HeistContractPlan plan) =>
        p.Layout.Level?.TileQuestObjects.FirstOrDefault(t => t.Type == Path
            && HeistTrip.WingAt(p, (t.X, t.Y))?.WingIndex == plan.WingIndex);

    public static bool Unlocked(Player p) => p.Character.HasQuestFlag(Flag);

    static string Key(Player p, HeistContractPlan plan) => $"Heist.catch.{plan.WingIndex}.{p.Id}";

    static (int X, int Y)? Location(Player p, HeistContractPlan plan)
    {
        if (!plan.Blueprint || plan.Biome is not (1 or 6)) return null;
        if (Tile(p, plan) is { } tile) return (tile.X, tile.Y);
        int goal = plan.Route.Rooms.TakeWhile(r => r.Reward < 0).Count() - 1;
        if (goal < 0 || HeistTrip.Rooms(p, plan).ElementAtOrDefault(goal) is not { } vault) return null;
        // Mines and Sewers include LuckTrinket in their tile sets. The server's
        // generated room has the five display markers, but no sculpture object.
        var cases = vault.Room.Points.Where(pt => pt.Name.EndsWith("/HeistChestMarker", StringComparison.Ordinal)
            || pt.Name == "blueprint_reward_chest").Select(pt => AreaObjects.Place(vault, pt.X, pt.Y, pt.Angle)).ToArray();
        if (cases.Length == 0) return null;
        var (x, y, _) = cases[0];
        return Enumerable.Range(0, 8)
            .Select(i => p.Layout.Near((x + (int)(32 * Math.Cos(i * Math.PI / 4)), y + (int)(32 * Math.Sin(i * Math.PI / 4)))))
            .MaxBy(pos => cases.Min(c => (pos.X - c.X) * (pos.X - c.X) + (pos.Y - c.Y) * (pos.Y - c.Y)));
    }

    public static async Task Show(Player p, HeistContractPlan plan)
    {
        if (Unlocked(p) || Location(p, plan) is not { } at) return;
        string key = Key(p, plan);
        var instance = p.Instance;
        uint id = p.TakeObjectId();
        if (!instance.ContentState.TryAdd(key, id.ToString())) return;
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = p;
        try
        {
            var tile = Tile(p, plan);
            string type = tile is null ? AreaTransitionObject.MetadataPath : Path;
            byte[] Blob() => tile is null
                ? new AreaTransitionObject(at.X, at.Y, p.Layout.Hash, Model) { Label = Label.Value, Kind = 1 }.Blob()
                : new QuestObject(tile.X, tile.Y, Parts, tile.Rotation, tile.Z, Model) { InteractionFlags = 1 }.Blob();
            if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), Blob()),
                $"Heist wing {plan.WingIndex} The Catch 0x{id:x} at ({at.X}, {at.Y})", wake: true, awaitBirth: false))
                instance.ClearState(key);
            else if (tile is null)
                await PlayerOf(p).Tell("Touch The Catch in the curio room to reveal the Trinket equipment slot.");
        }
        finally { Program.ViewOf.Value = previous; }
    }

    public static async Task<bool> Use(Player p, HeistContractPlan plan, uint id, double time)
    {
        if (!p.Instance.ContentState.TryGetValue(Key(p, plan), out var text)
            || !uint.TryParse(text, out uint target) || id != target) return false;
        var instance = p.Instance;
        if (Unlocked(p) || p.PlayerLife <= 0 || Location(p, plan) is not { } at
            || !await WorldOf(p).WalkUpTo(at.X, at.Y, 10, time) || p.Instance != instance
            || p.Closed || p.LeavingArea || p.PlayerLife <= 0 || HeistTrip.WingAt(p)?.WingIndex != plan.WingIndex) return true;
        await SetQuestFlags(p, [Flag]);
        if (Tile(p, plan) is not null)
            await PlayerOf(p).Send(InstanceEntities.TransitionableUpdate(id, (byte)QuestObject.TransitionableIndex(Parts), 2),
                "Heist The Catch unlocked Trinket slot");
        else
        {
            var previous = Program.ViewOf.Value;
            Program.ViewOf.Value = p;
            try { await SendWorldRemoval(p, id, "Heist The Catch unlocked Trinket slot"); }
            finally { Program.ViewOf.Value = previous; }
        }
        return true;
    }
}

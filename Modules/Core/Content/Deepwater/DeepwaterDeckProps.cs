using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

// The deck's server-only scenery (BaseEvents server_only: the client has these only when the server creates them):
// BoatZoom (the deck's camera zoom and speed, on its initial position), GhostflameExhaust and GhostflamePipes (what the
// Bathysphere's ready 1 animates with ForEachInRangeOfType before its 1.3 s delayed opening) and ChartPortalLocator (the
// Bathysphere's minimap icon, shown 1.3 s after ready 1). hub.arm places all but the pipes, which are a tile object of
// DeepwaterHubBoat.tdt (record DeepwaterHubBoat_UpperDeckPipes_exact). The BlankSockets beside the Bathysphere are not
// created: BlankSocket.ao is an empty sound-loop rig, and the only thing their places point to is a rope beam
// (coastbathysphere.ot preloads Batysphere/rope_beam.ao) that no script creates; a beam needs MakeBeam, not mapped.
public sealed partial class DeepwaterModule
{
    const string BoatZoom = "Metadata/Terrain/Leagues/Deepwater/Objects/BoatZoom";
    const string GhostflameExhaust = "Metadata/Terrain/Leagues/Deepwater/Objects/GhostflameExhaust";
    /// <summary>The upper deck's pipes (UpperDeckPipes.ao, shared state <c>hide</c>: 1 stops rendering them). The type is not
    /// in client.db's object_types, so its components are the .ot's own, in order.</summary>
    const string GhostflamePipes = "Metadata/Terrain/Leagues/Deepwater/Objects/GhostflamePipes";
    const string GhostflamePipesModel = "Metadata/Terrain/Leagues/Deepwater/UpperDeckPipes/UpperDeckPipes.ao";
    static readonly string[] PipesComponents = ["Positioned", "BaseEvents", "Animated", "StateMachine"];
    /// <summary>The Bathysphere's minimap icon (MinimapIcon DeepwaterExtract): hidden at <c>ready</c> 0, shown 1.3 s after 1
    /// and at once when created at 1 or 2. Its room line has no model of its own (Animated {}): it takes the line's.</summary>
    internal const string ChartPortalLocator = "Metadata/Terrain/Doodads/Leagues/Deepwater/ChartPortalLocator";

    /// <summary>Creates the deck's server-only scenery and the Bathysphere's locator at <paramref name="ready"/>.</summary>
    async Task SpawnDeckProps(IModuleContext module, Player player, State state, int ready)
    {
        const string PropsKey = "Deepwater.deckProps", LocatorKey = "Deepwater.deckLocator";
        if (player.Instance is { } instance && !instance.ContentState.TryAdd(PropsKey, "1"))
        {
            state.Locator = instance.ContentState.TryGetValue(LocatorKey, out var saved) && uint.TryParse(saved, out uint id) ? id : 0;
            return;
        }
        var level = player.Layout.Level;
        var rooms = level?.RoomObjects ?? [];
        var tiles = level?.TileQuestObjects ?? [];
        bool pipes = false;
        foreach (var o in rooms)
        {
            if (o.Type is BoatZoom or GhostflameExhaust) await SpawnProp(module, player, o, null, null, null);
            else if (o.Type == GhostflamePipes) pipes |= await SpawnProp(module, player, o, PipesComponents, PipesStates(), GhostflamePipesModel) != 0;
        }
        if (!pipes)
            foreach (var o in tiles)
                if (o.Type == GhostflamePipes) await SpawnProp(module, player, o, PipesComponents, PipesStates(), GhostflamePipesModel);
        state.Locator = 0;
        if (rooms.FirstOrDefault(o => o.Type == ChartPortalLocator) is { } locator
            && await SpawnStateObject(module, player, locator, "ready", ready) is { } l)
        {
            state.Locator = l.Id;
            player.Instance?.ContentState.TryAdd(LocatorKey, l.Id.ToString());
        }
    }

    static StateMachineData PipesStates() =>
        ObjectTypes.All().Where(t => t.Type == GhostflamePipes).Select(t => ObjectTypes.StateMachine(t.Row, ObjectTypes.SharedStates())).FirstOrDefault()
        ?? new StateMachineData([0], 0, ["hide"]);

    /// <summary>A server-only scenery object at its line: the type's components (or <paramref name="fallback"/> for one
    /// client.db does not describe), its StateMachine's defaults, the line's height and scale, and the line's model when
    /// it is not the type's own. 0 when it cannot be written (logged once per entry).</summary>
    static async Task<uint> SpawnProp(IModuleContext module, Player player, PlacedTileObject at, IReadOnlyList<string>? fallback,
        StateMachineData? states, string? ownModel)
    {
        var modPlayer = PlayerOf(player);
        var info = QuestObjectTypes.Find(at.Type);
        var components = info?.Components ?? fallback;
        if (components is null || components.Count == 0)
        {
            module.Log($"{modPlayer.Character}: {at.Type} has no components to write; not created");
            return 0;
        }
        if (components.Contains("StateMachine"))
            states ??= ObjectTypes.All().Where(t => t.Type == at.Type).Select(t => ObjectTypes.StateMachine(t.Row, ObjectTypes.SharedStates())).FirstOrDefault();
        if (!QuestObject.CanSerialize(components, states is not null))
        {
            module.Log($"{modPlayer.Character}: {at.Type} is not an object the server writes ({string.Join(", ", components)})");
            return 0;
        }
        string? own = info?.AnimatedModel ?? ownModel;
        string? model = string.IsNullOrEmpty(at.Model) || string.Equals(at.Model, own, StringComparison.OrdinalIgnoreCase) ? null : at.Model;
        uint id = player.TakeObjectId();
        var blob = new QuestObject(at.X, at.Y, components, at.Rotation, float.IsNaN(at.Z) ? null : at.Z, model)
        {
            StateMachine = components.Contains("StateMachine") ? states : null,
            Scale = at.Scale > 0f && !float.IsNaN(at.Scale) ? at.Scale : 1f,
        }.Blob();
        if (!await global::Game.SendWorldCreate(modPlayer, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(at.Type), blob),
            $"0x02bb {at.Type.Split('/')[^1]} 0x{id:x} at ({at.X}, {at.Y})")) return 0;
        await global::Game.SendWorldRecord(modPlayer, id, InstanceProtocol.EnterWakeZone(id));
        return id;
    }

    /// <summary>The deck's CollectionChest (hub.arm, the room line's CollectionChest01.ao): targetable with QF 3547
    /// DeepwaterStoredItemsInExtractionChest while the collection (114) holds items, and its click opens the Loot window
    /// (0x7b kind 0x6f) over 114, as the run deck's does. On The Sovereign the chest keeps its line's model: its
    /// <c>amount_looted</c> follows ruleset 171's mode 4, which this area must not have (03 §8).</summary>
    const string CollectionChest = "Metadata/Terrain/Leagues/Deepwater/Objects/CollectionChest";
    const byte CollectionUi = 0x6f;

    /// <summary>The standalone Sovereign's CollectionChest (an encounter's deck gets the run's, DeepwaterExtraction).</summary>
    async Task SpawnHubChest(IModuleContext module, Player player, State state)
    {
        state.Chest = 0;
        if (PlayerOf(player).AreaId != HubId) return;
        if ((player.Layout.Level?.RoomObjects ?? []).FirstOrDefault(o => o.Type == CollectionChest) is not { } at) return;
        uint id = await SpawnProp(module, player, at, null, null, null);
        if (id == 0) return;
        var info = QuestObjectTypes.Find(CollectionChest);
        if (info is { Blocking: true }) player.SetObjectBlocker(id, at.X, at.Y, Math.Max(1, info.Size), info.ActorOrChest,
            collisionRadius: null, blocks: null, phased: true);
        (state.Chest, state.ChestAt, state.ChestReach) = (id, (at.X, at.Y), (info?.Size ?? 1) + 2);
    }

    /// <summary>A click on the standalone Sovereign's CollectionChest: the Loot window over the collection.</summary>
    async Task UseHubChest(Player player, State state, double at)
    {
        if (!await WorldOf(player).WalkUpTo(state.ChestAt.X, state.ChestAt.Y, state.ChestReach, at)) return;
        player.StashOpen = false;
        player.GuildStashOpen = false;
        player.TradeStashOpen = false;
        player.BenchOpen = false;
        player.ModuleWindow = DeepwaterExtraction.CollectionWindow;
        player.ModuleWindowAnchor = (DeepwaterExtraction.CollectionWindow, state.ChestAt.X, state.ChestAt.Y);
        await PlayerOf(player).Send(InstanceWaypoints.OpenUi(CollectionUi, state.Chest),
            $"0x007b open CollectionInventory (kind 0x{CollectionUi:x2}, inventory {DeepwaterExtraction.CollectionRow}) at The Sovereign's CollectionChest 0x{state.Chest:x}");
    }

    /// <summary>The Bathysphere hanging over Valerie's cove on the Deepwater Coast (toisland.arm, MainBathysphereCoast01.ao
    /// at height 223, scale 0.65): server_only, and the rest is the client's (descend_idle_01 with its lights off, then on
    /// its ProximityTrigger the light fade, descend_01 with the TheCoast stings and the DeepwaterCoast interlude).</summary>
    const string CoastBathysphere = "Metadata/Terrain/Leagues/Deepwater/Objects/CoastBathysphere";

    static async Task SpawnCoastBathysphere(IModuleContext module, Player player)
    {
        if (PlayerOf(player).AreaId != Coast) return;
        // The Coast's other variants place none.
        if ((player.Layout.Level?.RoomObjects ?? []).FirstOrDefault(o => o.Type == CoastBathysphere) is not { } at) return;
        await SpawnProp(module, player, at, null, null, null);
    }

    /// <summary>The Bathysphere's <c>ready</c> as another member's armed run left it (DeepwaterStart): 1 while it opens, 2
    /// once open, 0 when no member on this deck has a run armed. A second party member arriving then sees it open.</summary>
    int DeckPortalReady(Player player)
    {
        foreach (var member in DeepwaterLoot.Members(player))
            if (member != player && IsOnDeck(member) && _states.TryGetValue(PlayerOf(member), out var other) && other.Armed is not null)
                return other.PortalOpenAt > 0 ? 1 : 2;
        return 0;
    }
}

using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Wildwood;

/// <summary>
/// Object type constants and wire builders for Viridian Wildwood objects (Twisted Burrow, wisps,
/// light pickups, Funerary Altars, Nameless Shrines, Wells, Wisp Conversion Tree, and Azmeri chests).
/// </summary>
public static class WildwoodWire
{
    public const string WoodsEntranceType = "Metadata/Terrain/Leagues/Azmeri/WoodsEntrance";
    public const string WoodsEntranceTransitionType = "Metadata/Terrain/Leagues/Azmeri/WoodsEntranceTransition";
    public const string FuelResupplyType = "Metadata/MiscellaneousObjects/Azmeri/AzmeriFuelResupply";
    public const string LightBombType = "Metadata/MiscellaneousObjects/Azmeri/AzmeriLightBomb";
    public const string FlaskRefillType = "Metadata/MiscellaneousObjects/Azmeri/AzmeriFlaskRefill";
    public const string DustConverterType = "Metadata/MiscellaneousObjects/Azmeri/AzmeriDustConverter";
    public const string OmenChestType = "Metadata/Chests/LeagueAzmeri/OmenChest";
    public const string GenericChestType = "Metadata/Chests/LeagueAzmeri/EncounterChestGeneric";
    public const string SpiderChestType = "Metadata/Chests/LeagueAzmeri/EncounterChestSpider";
    public const string CorpseChestType = "Metadata/Chests/LeagueAzmeri/EncounterChestPictCorpse";
    public const string TuberChestType = "Metadata/Chests/LeagueAzmeri/EncounterChestTreantTuber";

    public static readonly string[] EffigyTypes =
    [
        "Metadata/MiscellaneousObjects/Azmeri/AzmeriBuffEffigySmall",
        "Metadata/MiscellaneousObjects/Azmeri/AzmeriBuffEffigyMedium",
        "Metadata/MiscellaneousObjects/Azmeri/AzmeriBuffEffigyLarge",
    ];

    // Indexed by [AzmeriRuleset.Dust*, tier 0=Low, 1=Medium, 2=High]
    static readonly string[,] WispTypes =
    {
        {
            "Metadata/MiscellaneousObjects/Azmeri/AzmeriResourceVoodooLow",
            "Metadata/MiscellaneousObjects/Azmeri/AzmeriResourceVoodoo",
            "Metadata/MiscellaneousObjects/Azmeri/AzmeriResourceVoodooHigh",
        },
        {
            "Metadata/MiscellaneousObjects/Azmeri/AzmeriResourceWardenLow",
            "Metadata/MiscellaneousObjects/Azmeri/AzmeriResourceWarden",
            "Metadata/MiscellaneousObjects/Azmeri/AzmeriResourceWardenHigh",
        },
        {
            "Metadata/MiscellaneousObjects/Azmeri/AzmeriResourcePrimalistLow",
            "Metadata/MiscellaneousObjects/Azmeri/AzmeriResourcePrimalist",
            "Metadata/MiscellaneousObjects/Azmeri/AzmeriResourcePrimalistHigh",
        },
    };

    public static string WispType(int dustType, int tier) =>
        WispTypes[Math.Clamp(dustType, 0, 2), Math.Clamp(tier, 0, 2)];

    static IReadOnlyList<string> ComponentsOf(string typePath, IReadOnlyList<string> fallback) =>
        QuestObjectTypes.Find(typePath)?.Components ?? fallback;

    static readonly string[] EntranceFallback = ["Positioned", "BaseEvents", "Animated", "TriggerableBlockage", "StateMachine", "ControlZone", "MinimapIcon"];
    static readonly string[] PickupFallback = ["Positioned", "BaseEvents", "Animated", "Transitionable", "LimitedLifespan"];
    static readonly string[] FuelFallback = ["Positioned", "BaseEvents", "Animated", "Transitionable", "LimitedLifespan", "Functions"];
    static readonly string[] InteractableFallback = ["Positioned", "BaseEvents", "InteractionAction", "StateMachine", "Transitionable", "Animated"];
    static readonly string[] AltarFallback = ["Positioned", "BaseEvents", "InteractionAction", "StateMachine", "Transitionable", "Stats", "ObjectMagicProperties", "Animated"];
    static readonly string[] ChestFallback = ["Positioned", "BaseEvents", "Animated", "Chest", "Stats", "ObjectMagicProperties", "InteractionAction", "StateMachine", "MinimapIcon", "Transitionable"];

    public static int ComponentIndex(string typePath, string component, IReadOnlyList<string> fallback)
    {
        var comps = ComponentsOf(typePath, fallback);
        for (int i = 0; i < comps.Count; i++)
            if (comps[i] == component) return i;
        return -1;
    }

    public static byte EntranceStateMachineIndex =>
        (byte)Math.Max(0, ComponentIndex(WoodsEntranceType, "StateMachine", EntranceFallback));

    public static byte EntranceTransitionableIndex => 8; // AreaTransitionObject.ComponentOrder (7 + BaseEvents) -> index 8

    public static byte[] WoodsEntranceBlob(int x, int y, bool open)
    {
        var sm = new StateMachineData([open ? 1 : 0], 0, ["open"]);
        if (open) sm = sm.Set("open", 1);
        return new QuestObject(x, y, ComponentsOf(WoodsEntranceType, EntranceFallback), Blocked: !open)
        {
            Awake = true,
            StateMachine = sm,
        }.Blob();
    }

    public static byte[] WoodsEntranceTransitionBlob(int x, int y, ushort destAreaHash, bool open, byte kind = 2) =>
        new AreaTransitionObject(x, y, destAreaHash, Type: WoodsEntranceTransitionType)
        {
            Kind = kind,
            TransitionState = (byte)(open ? 2 : 1),
        }.Blob();

    public static byte[] WispPickupBlob(string typePath, int x, int y) =>
        new QuestObject(x, y, ComponentsOf(typePath, PickupFallback), TransitionState: 1) { Awake = true }.Blob();

    public static byte[] FuelResupplyBlob(int x, int y) =>
        new QuestObject(x, y, ComponentsOf(FuelResupplyType, FuelFallback), TransitionState: 1) { Awake = true }.Blob();

    public static byte[] LightBombBlob(int x, int y) =>
        new QuestObject(x, y, ComponentsOf(LightBombType, PickupFallback), TransitionState: 1) { Awake = true }.Blob();

    public static byte[] InteractableBlob(string typePath, int x, int y, StateMachineData sm, bool activated = false) =>
        new QuestObject(x, y, ComponentsOf(typePath, InteractableFallback), TransitionState: (byte)(activated ? 2 : 1))
        {
            Awake = true,
            InteractionFlags = (byte)(activated ? 0 : 1),
            StateMachine = sm,
        }.Blob();

    public static byte[] AltarBlob(string altarType, int x, int y, int altarSize = 1, bool activated = false)
    {
        var sm = new StateMachineData([activated ? 1 : 0, altarSize], 0, ["activated", "altar_size"]);
        if (activated) sm = sm.Set("activated", 1);
        sm = sm.Set("altar_size", altarSize);
        return new QuestObject(x, y, ComponentsOf(altarType, AltarFallback), TransitionState: (byte)(activated ? 2 : 1))
        {
            Awake = true,
            InteractionFlags = (byte)(activated ? 0 : 1),
            StateMachine = sm,
        }.Blob();
    }

    public static byte[] DustConverterBlob(int x, int y, bool activated = false, int dustColour = 4)
    {
        var sm = new StateMachineData([activated ? 1 : 0, dustColour], 0, ["activated", "dust_colour"]);
        if (activated) sm = sm.Set("activated", 1);
        if (dustColour != 4) sm = sm.Set("dust_colour", dustColour);
        return InteractableBlob(DustConverterType, x, y, sm, activated);
    }

    public static byte[] EffigyOrWellBlob(string typePath, int x, int y, bool activated = false)
    {
        var sm = new StateMachineData([activated ? 1 : 0], 0, ["activated"]);
        if (activated) sm = sm.Set("activated", 1);
        return InteractableBlob(typePath, x, y, sm, activated);
    }

    public static byte[] AzmeriChestBlob(string chestType, int x, int y, bool opened = false, bool locked = false, string? model = null)
    {
        // EncounterChest* rows have no .ot model of their own; they are Chests.dat rows whose AOFiles model the client
        // gets through the Animated component (OmenChest's own .ot keeps Model null unless a caller overrides it).
        model ??= QuestObjectTypes.Find(chestType)?.Model;
        var sm = new StateMachineData([locked ? 1 : 0], 0, ["locked"]);
        if (locked) sm = sm.Set("locked", 1);
        return new QuestObject(x, y, ComponentsOf(chestType, ChestFallback), Model: model, TransitionState: (byte)(opened ? 2 : 1), Opened: opened)
        {
            Awake = true,
            InteractionFlags = (byte)(opened || locked ? 0 : 1),
            StateMachine = sm,
        }.Blob();
    }
}

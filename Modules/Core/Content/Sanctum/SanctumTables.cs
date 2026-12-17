using System.Text.Json;
using GameServer.Core;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// Read-only 3.29 Forbidden Sanctum catalogs loaded from <c>client.db</c> and <c>world.db</c>:
/// floors, room layouts, room types, all 129 persistent effects (Minor/Major Boons, Minor/Major Afflictions, Pacts),
/// deferred currency rewards, monster life scaling, enemy pools, relic bases, relic mod pool, and boss unique drops.
/// </summary>
public static class SanctumTables
{
    public const string FoyerAreaId = "SanctumFoyer_Fellshrine";
    public const string StartFoyerAreaId = "SanctumFoyer_Start";
    public const string BeyondAreaId = "SanctumLycia2";
    public const string TerrainPluginName = "SanctumPlugin";

    // Verified clickable object_types paths + retail .ao visuals from church_intro.arm and Sanctum reward rooms.
    public const string DiviniaAirlockNpcId = "Metadata/NPC/League/Sanctum/SanctumNPCAirlock";
    public const string DiviniaMerchantNpcId = "Metadata/NPC/League/Sanctum/SanctumNPCMerchant";
    public const string DiviniaModel = "Metadata/NPC/League/Sanctum/Valencienne/Valencienne.ao";
    // Server-spawned clickables use SanctumMapDevice: SanctumRelicDevice has no default .ao (only church_intro.arm's
    // altar placement gives it one) and the client never sent a use for a spawned one (live 2026-11-28, with
    // InteractionAction on), while SanctumMapDevice doors with other models were used.
    public const string ClickableObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumMapDevice";
    // The Relic Altar is its own type (hover title "Relic Altar"): targetable once the player holds the league flag
    // SanctumFreeRelicTaken (SanctumRelicSlots grants it on reaching the Sanctum), which is why a spawned one was not
    // clickable before (live 2026-11-28).
    public const string RelicAltarObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumRelicDevice";
    public const string MerchantObjectId = ClickableObjectId;
    public const string RelicLockerObjectId = "Metadata/MiscellaneousObjects/Sanctum/SanctumLocker";
    public const string EntranceDoorObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumMapDevice";
    public const string MapDeviceObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumMapDevice";
    public const string ReturnPortalObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumMapDevice";
    public const string LyciaPortalObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumMapDevice";
    // Retail reward-room types (reward_*.arm placements): their WorldDescription names them ("Fountain", "Pact"...).
    public const string HealingFountainObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumFountain";
    public const string BoonFountainObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumFountainBoon";
    public const string CursedFountainObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumFountainCursed";
    public const string RainbowFountainObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumFountainRainbow";
    public const string DealObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumDealObject";
    public const string DeferralObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumDeferralObject";

    /// <summary>Server component order and shared states of types whose .ot is not in the extracted object_types.</summary>
    public sealed record ObjectSpec(string[] Components, string[] States, int[] Values);

    // Merged per scripts/re/ot_components.py rules: Positioned first, then parent-first sections, first position kept,
    // client blocks skipped. SanctumFountain* extends SanctumFountainBase extends SanctumRewardObjectBase
    // (BaseEvents, InteractionAction, StateMachine "activated", MinimapIcon); the leaf adds Animated and
    // "interact_cost = N". SanctumDealObject extends nothing.
    static readonly string[] FountainComponents =
        ["Positioned", "BaseEvents", "InteractionAction", "StateMachine", "MinimapIcon", "Animated"];
    public static readonly IReadOnlyDictionary<string, ObjectSpec> ExplicitObjectSpecs = new Dictionary<string, ObjectSpec>
    {
        [HealingFountainObjectId] = new(FountainComponents, ["activated", "interact_cost"], [0, 5]),
        [BoonFountainObjectId] = new(FountainComponents, ["activated", "interact_cost"], [0, 150]),
        [CursedFountainObjectId] = new(FountainComponents, ["activated", "interact_cost"], [0, 5]),
        [RainbowFountainObjectId] = new(FountainComponents, ["activated", "interact_cost"], [0, 5]),
        [DeferralObjectId] = new(FountainComponents, ["activated", "interact_cost", "disabled"], [0, 5, 0]),
        [DealObjectId] = new(["Positioned", "BaseEvents", "Animated", "InteractionAction", "StateMachine", "MinimapIcon"], ["activated"], [0]),
        // SanctumAirlockTransition.ot: sanctum_ready 0 = untargetable, 1 = targetable with its minimap icon. The client
        // labels it itself (BaseEvents on_construction_complete -> setup_sanctum_entrance, 0x141758820).
        [AirlockTransitionObjectId] = new(["Positioned", "BaseEvents", "Animated", "InteractionAction", "StateMachine", "MinimapIcon"], ["sanctum_ready"], [0]),
        // SanctumGoldConverter.ot ("Gilded Font": "Converts 50% of your Aureus to Gold") extends nothing; "activated" 1
        // turns its targeting and minimap icon off. Targetable needs IsMapOwner.
        [GoldConverterObjectId] = new(["Positioned", "BaseEvents", "Animated", "InteractionAction", "StateMachine", "MinimapIcon"], ["activated"], [0]),
    };

    public const string GoldConverterObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumGoldConverter";
    /// <summary>reward_final_01.arm's Gilded Font model.</summary>
    public const string GoldConverterModel = "Metadata/Terrain/Doodads/Mtx/Act5/hideoutdoodads_socket2.ao";
    public const string GoldConversionSurgeArt = "Metadata/Effects/Environment/League_Sanctum/GoldConverter/GoldConversionSurge.ao";

    public const string AirlockTransitionObjectId = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumAirlockTransition";
    public const string AirlockMapDeviceModel = "Metadata/Terrain/Doodads/Act5/Theopolis/Reliquary/lore_book_v01_01.ao";

    /// <summary>The airlock for <paramref name="doors"/> room choices (SanctumAirlocks: SanctumFoyer_{floor}_{1..3}, one to
    /// three doors, named after the floor).</summary>
    public static ushort? AirlockAreaHash(int floor, int doors) =>
        AreaTransitionCatalog.HashOf($"SanctumFoyer_{Math.Clamp(floor, 0, 3) + 1}_{Math.Clamp(doors, 1, 3)}");

    /// <summary>SanctumAirlocks __col2: for each door count, the door each room choice opens (choice index -> door index).</summary>
    public static int DoorForChoice(int floor, int doors, int choice) =>
        DoorOrders.TryGetValue((floor, doors), out var order) && choice >= 0 && choice < order.Length && order[choice] >= 0
            ? order[choice] : choice;

    static Dictionary<(int Floor, int Doors), int[]> DoorOrders = [];

    public static bool IsSanctumAirlockArea(ushort areaHash) =>
        areaHash != 0 && AirlockAreaHashes.Contains(areaHash);

    /// <summary>Areas that run ClientSanctumAirlock (134): the Foyer and the floor airlocks.</summary>
    public static bool UsesAirlockRules(ushort areaHash) => IsSanctumFoyerArea(areaHash) || IsSanctumAirlockArea(areaHash);

    static HashSet<ushort> AirlockAreaHashes = [];

    /// <summary>WorldAreas row of Beyond (SanctumLycia2): the "link subarea" of Lycia's room.</summary>
    public static int BeyondWorldAreaRow { get; private set; } = -1;

    static void LoadAirlockAreas()
    {
        var set = new HashSet<ushort>();
        for (int f = 1; f <= 4; f++)
            for (int n = 1; n <= 3; n++)
            {
                if (AreaTransitionCatalog.HashOf($"SanctumFoyer_{f}_{n}") is ushort a) set.Add(a);
                if (AreaTransitionCatalog.HashOf($"SanctumFoyerChain_{f}_{n}") is ushort c) set.Add(c);
            }
        AirlockAreaHashes = set;

        var areas = ClientTables.TableOrEmpty("WorldAreas");
        BeyondWorldAreaRow = -1;
        for (int r = 0; r < areas.Count; r++)
            if (areas[r].TextOrNull("Id") == BeyondAreaId) { BeyondWorldAreaRow = r; break; }

        var orders = new Dictionary<(int Floor, int Doors), int[]>();
        var table = ClientTables.TableOrEmpty("SanctumAirlocks");
        for (int r = 0; r < table.Count; r++)
        {
            var row = table[r];
            if (row.IntOrNull("Floor") is int floor && row.IntOrNull("__col1") is int doors && row.Has("__col2"))
                orders[(floor, doors)] = row.Ints("__col2");
        }
        DoorOrders = orders;
    }
    // Concrete Chests rows: their *Base parents are not instantiable on the client ("Unknown object type serialized by
    // server"); the rows' own .ot files are not extracted, so components come from Chests.InheritsFrom.
    /// <summary>ClientStrings "Stairs" (row 49) HASH32: the label of the encounter room's way into its reward room.</summary>
    public const uint StairsLabelHash = 2138038182;
    /// <summary>ClientStrings "Portal" (row 109) HASH32: the Sanctum's return portals.</summary>
    public const uint PortalLabelHash = 1204384410;

    /// <summary>The floor's airlock area (WorldAreas SanctumFoyer_{floor}_1, named after the floor, e.g. "Sanctum Archives").</summary>
    public static ushort? AirlockAreaHash(int floor) =>
        AreaTransitionCatalog.HashOf($"SanctumFoyer_{Math.Clamp(floor, 0, 3) + 1}_1");

    public const string MajorChestObjectId = "Metadata/Chests/LeagueSanctum/SanctumMajorChest_01";
    public const string ModerateChestObjectId = "Metadata/Chests/LeagueSanctum/SanctumModerateChest_01";
    public const string FloorFinalRewardChestId = "Metadata/Chests/LeagueSanctum/FloorFinalRewardChest";
    public const string FloorFinalBonusChestId = "Metadata/Chests/LeagueSanctum/FloorFinalBonusChest";
    public const string ForbiddenTomeBaseId = "Metadata/Items/Sanctum/SanctumKey";

    // Retail .ao visual models for fountains, portals, and pacts.
    public const string SanctumPortalModel = "Metadata/Effects/Microtransactions/Town_Portals/SanctumPortal/SanctumPortal.ao";
    public const string HealingFountainModel = "Metadata/Effects/Environment/League_Sanctum/water_fountain/FountainObjects02_1_Held.ao";
    public const string BoonFountainModel = "Metadata/Effects/Environment/League_Sanctum/water_fountain/FountainObjects02_1_Gold_Held.ao";
    public const string CursedFountainModel = "Metadata/Effects/Environment/League_Sanctum/water_fountain/FountainObjects02_1_Purple_Held.ao";
    public const string RainbowFountainModel = "Metadata/Effects/Environment/League_Sanctum/water_fountain/FountainObjects02_1_Rainbow_Held.ao";
    public const string DealObjectModel = "Metadata/Terrain/Doodads/Hideouts/PandemoniumMysteryBox/Demonic Objects/Cage_04.ao";
    public const string DeferralObjectModel = "Metadata/Terrain/Doodads/Leagues/Hellscape/HellPaleB_02.ao";

    // Persistent effect category IDs from SanctumPersistentEffectCategories.
    public const int CategoryMinorAffliction = 1;
    public const int CategoryMinorBoon = 2;
    public const int CategoryMajorAffliction = 3;
    public const int CategoryMajorBoon = 4;
    public const int CategoryPact = 5;
    public const int CategoryDeferredNow = 8;
    public const int CategoryDeferredFloor = 6;
    public const int CategoryDeferredSanctum = 7;

    // RoomType row indices from SanctumRoomTypes.
    public const int RoomExplore = 0;
    public const int RoomArena = 1;
    public const int RoomLair = 2;
    public const int RoomMaze = 3;
    public const int RoomGauntlet = 4;
    public const int RoomMiniboss = 5;
    public const int RoomVault = 6;
    public const int RoomPuzzle = 7;
    public const int RoomBoss = 8;
    public const int RewardMerchant = 9;
    public const int RewardFountain = 10;
    public const int RewardDeal = 11;
    public const int RewardDeferral = 12;
    public const int RewardCurseFountain = 13;
    public const int RewardBoonFountain = 14;
    public const int RewardRainbowFountain = 15;
    public const int RewardTreasure = 16;
    public const int RewardTreasureMinor = 17;
    public const int RewardFinal = 18;

    public sealed record FloorInfo(int Index, string Id, string AreaId, ushort AreaHash, string DisplayName, string Description);
    public sealed record RoomInfo(int Row, string Id, string ArmFile, int RoomType, int Floor);
    public sealed record RoomTypeInfo(int Row, string Id, bool IsReward, string Description, string[] FloorNames);
    public sealed record PersistentEffectInfo(int Row, string Id, string Name, int Category, uint[] StatKeys, int[] StatValues, string BoonDesc, string CurseDesc, ushort Hash16)
    {
        public string Description => !string.IsNullOrWhiteSpace(BoonDesc) ? BoonDesc : CurseDesc;
        public bool IsBoon => Category is CategoryMinorBoon or CategoryMajorBoon;
        public bool IsAffliction => Category is CategoryMinorAffliction or CategoryMajorAffliction;
        public bool IsMajor => Category is CategoryMajorBoon or CategoryMajorAffliction;
    }
    public sealed record DeferredRewardCategoryInfo(int Row, int BaseItemTypeRow, string Name, string BaseItemId);
    public sealed record DeferredRewardInfo(int Row, string Id, int EffectCategory, int RewardCategoryRow, int StackCount);
    /// <summary>A "right now" Offer reward: a SanctumSelectionDisplayOverride currency row (Currency&lt;Name&gt;&lt;Count&gt;,
    /// e.g. CurrencyRegalOrb4), which the Offer window shows as "Receive {Count}x {currency} right now".</summary>
    public sealed record NowRewardInfo(int Row, string Id, int RewardCategoryRow, int StackCount);
    public static IReadOnlyList<NowRewardInfo> NowRewards { get; private set; } = [];
    /// <summary>Merchant Relic offer display overrides: <c>BaseItemTypes.Id</c> → <c>SanctumSelectionDisplayOverride</c> row.</summary>
    public static IReadOnlyDictionary<string, int> RelicPurchaseOverrides { get; private set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    /// <summary>Relic Altar 5×4 grid slots (<c>RelicInventoryLayout</c>): (x, y) → required LeagueQuestFlag id.</summary>
    public static IReadOnlyDictionary<(int X, int Y), int> RelicAltarCellFlags { get; private set; } = new Dictionary<(int X, int Y), int>();

    public static ushort? TerrainPluginId { get; private set; }
    public static byte? SanctumRulesRow { get; private set; }
    public static byte? SanctumAirlockRulesRow { get; private set; }
    public static byte? SanctumHubRulesRow { get; private set; }

    public static ushort FoyerAreaHash { get; private set; }
    public static ushort StartFoyerAreaHash { get; private set; }
    public static ushort BeyondAreaHash { get; private set; }

    public static IReadOnlyList<FloorInfo> Floors => FloorArray;

    /// <summary>The four floors as an array: the area checks below run every tick and hit in every area, so they loop
    /// over it without LINQ (no closure or enumerator allocated).</summary>
    static FloorInfo[] FloorArray = [];
    public static IReadOnlyList<RoomInfo> Rooms { get; private set; } = [];
    public static IReadOnlyDictionary<int, RoomTypeInfo> RoomTypes { get; private set; } = new Dictionary<int, RoomTypeInfo>();
    public static IReadOnlyList<PersistentEffectInfo> Effects { get; private set; } = [];
    public static IReadOnlyDictionary<int, PersistentEffectInfo> EffectsByRow { get; private set; } = new Dictionary<int, PersistentEffectInfo>();
    public static IReadOnlyDictionary<string, PersistentEffectInfo> EffectsById { get; private set; } = new Dictionary<string, PersistentEffectInfo>(StringComparer.OrdinalIgnoreCase);
    public static IReadOnlyList<PersistentEffectInfo> MinorBoons { get; private set; } = [];
    public static IReadOnlyList<PersistentEffectInfo> MajorBoons { get; private set; } = [];
    public static IReadOnlyList<PersistentEffectInfo> MinorAfflictions { get; private set; } = [];
    public static IReadOnlyList<PersistentEffectInfo> MajorAfflictions { get; private set; } = [];
    public static IReadOnlyList<PersistentEffectInfo> Pacts { get; private set; } = [];
    public static IReadOnlyDictionary<int, DeferredRewardCategoryInfo> DeferredCategories { get; private set; } = new Dictionary<int, DeferredRewardCategoryInfo>();

    /// <summary>The top currencies (Mirror of Kalandra, Divine Orb, Volatile Vaal Orb) are offered from the third floor on.</summary>
    public const int TopCurrencyFirstFloor = 2;
    static readonly HashSet<string> TopCurrencies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Metadata/Items/Currency/CurrencyDuplicate", "Metadata/Items/Currency/CurrencyModValues",
        "Metadata/Items/Currency/CurrencyHellscapeModValues",
    };

    /// <summary>Whether a reward category can appear on <paramref name="floor"/> (0-based).</summary>
    public static bool OfferedOnFloor(int category, int floor) => OfferedOnFloor(category, floor, existingPreview: false);

    /// <summary>Whether a reward category can appear on <paramref name="floor"/> (0-based). A saved floor preview
    /// may still contain Veiled Scarabs from the Sextant migration; fresh offers exclude them.</summary>
    /// <remarks>SanctumSelectionDisplayOverride row 99 (RewardCategory 22, Item 208 CurrencyStackedScarab) has the legacy
    /// Id CurrencyAwakenedSextant3; legacy previews map through it unchanged, while fresh rolls skip the category.</remarks>
    public static bool OfferedOnFloor(int category, int floor, bool existingPreview) =>
        DeferredCategories.TryGetValue(category, out var cat) && !string.IsNullOrEmpty(cat.BaseItemId)
        && (existingPreview || cat.BaseItemId != global::Game.VeiledScarab)
        && (floor >= TopCurrencyFirstFloor || !TopCurrencies.Contains(cat.BaseItemId));
    public static IReadOnlyList<DeferredRewardInfo> DeferredRewards { get; private set; } = [];
    public static IReadOnlyDictionary<int, int> LifeScalingByLevel { get; private set; } = new Dictionary<int, int>();
    public static IReadOnlyDictionary<int, int> FodderLifeScalingByLevel { get; private set; } = new Dictionary<int, int>();

    /// <summary>Regular Sanctum Relic bases from 3.29 (ModDomain = 7).</summary>
    public static readonly string[] RelicBaseIds =
    [
        "Metadata/Items/Relics/SanctumRelic1x2", // Censer Relic (1x2)
        "Metadata/Items/Relics/SanctumRelic1x3", // Processional Relic (1x3)
        "Metadata/Items/Relics/SanctumRelic1x4", // Candlestick Relic (1x4)
        "Metadata/Items/Relics/SanctumRelic2x1", // Urn Relic (2x1)
        "Metadata/Items/Relics/SanctumRelic2x2", // Coffer Relic (2x2)
        "Metadata/Items/Relics/SanctumRelic3x1", // Tome Relic (3x1)
        "Metadata/Items/Relics/SanctumRelic4x1", // Papyrus Relic (4x1)
    ];

    /// <summary>Lycia, Herald of the Scourge's guaranteed Unique Relic: weight in tenths of a percent and the area level it
    /// needs (PoE Wiki "Lycia" drops, estimated over 4,042 kills, 3.25–3.28).</summary>
    public static readonly (string Name, int MinAreaLevel, int Weight)[] LyciaUniqueRelicPool =
    [
        ("The First Crest", 68, 270),
        ("The Night Lamp", 68, 230),
        ("The Blood of Innocence", 68, 225),
        ("The Hour of Divinity", 68, 80),
        ("The Chains of Castigation", 68, 15),
        ("The Broken Censer", 70, 95),
        ("The Gilded Chalice", 70, 40),
        ("The Power and the Promise", 75, 35),
        ("The Second Sacrament", 80, 10),
        ("The Original Scripture", 80, 1),
    ];

    /// <summary>Lycia's extra drops that only a Unique Relic's <c>map_lycia2_drop_additional_*</c> mod grants (the relic's
    /// mod Id, the unique and the area level it needs; same wiki table). Nothing else drops these.</summary>
    public static readonly (string RelicMod, string Unique, int MinAreaLevel)[] LyciaRelicUniqueDrops =
    [
        ("SanctumUniqueRelicBalanceOfTerror", "The Balance of Terror", 68),
        ("SanctumUniqueRelicSandstormVisage", "Sandstorm Visage", 75),
        ("SanctumUniqueRelicEternalDamnation", "Eternal Damnation", 68),
        ("SanctumUniqueRelicWindsOfFate", "The Winds of Fate", 83),
        ("SanctumUniqueRelicOriginalSin", "Original Sin", 83),
    ];

    /// <summary>The Night Lamp / The Broken Censer: <c>map_lycia2_drop_additional_sanctum_key</c> extra Forbidden Tomes.</summary>
    public static readonly (string RelicMod, int Tomes)[] LyciaRelicTomeDrops =
    [
        ("SanctumUniqueRelicAdditionalSanctumKey1", 1),
        ("SanctumUniqueRelicAdditionalSanctumKey2", 2),
    ];

    public const string OriginalScriptureName = "The Original Scripture";

    // Floor bosses (3.29 exact MonsterVarieties).
    public static readonly string[][] FloorBossIds =
    [
        ["Metadata/Monsters/LeagueSanctum/Boss/GargoyleBoss"],                                                              // Floor 1: Varakath, the Waxen
        ["Metadata/Monsters/LeagueSanctum/Boss/SentinelMaceBoss", "Metadata/Monsters/LeagueSanctum/Boss/SentinelUnarmedBoss_"], // Floor 2: Braom & Uzar
        ["Metadata/Monsters/LeagueSanctum/Boss/TemplarReaperBoss_"],                                                        // Floor 3: Xenathar, Templar Reaper
        ["Metadata/Monsters/LeagueSanctum/Boss/LyciaBoss"],                                                                 // Floor 4: Lycia, Unholy Heretic
    ];

    public const string LyciaTrueFormBossId = "Metadata/Monsters/LeagueSanctum/Boss/Lycia2Boss";

    // Minibosses (Scriptorium / Reliquary / Sanctum Bellum / Mausoleum).
    public static readonly string[] MinibossIds =
    [
        "Metadata/Monsters/LeagueSanctum/Boss/CrimsonPriestBoss", // Crimson Archbishop
        "Metadata/Monsters/LeagueSanctum/Boss/BurnBoss",          // Greater Wraith
        "Metadata/Monsters/LeagueSanctum/Boss/PurifierBoss__",    // Aureate Guardian
        "Metadata/Monsters/LeagueSanctum/Boss/LithomancerBoss",   // Colossal Lithomancer
    ];

    static readonly HashSet<string> BossIdSet = new(
        FloorBossIds.SelectMany(static floor => floor).Concat(MinibossIds).Append(LyciaTrueFormBossId),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>A floor's boss, a miniboss or Lycia's second form.</summary>
    public static bool IsBoss(string? varietyId) => !string.IsNullOrEmpty(varietyId) && BossIdSet.Contains(varietyId);

    public static bool IsGuard(string? varietyId) => !string.IsNullOrEmpty(varietyId)
        && varietyId.StartsWith("Metadata/Monsters/LeagueSanctum/Guards/", StringComparison.OrdinalIgnoreCase);

    // Sanctum Guards (3.29 exact MonsterVarieties).
    public static readonly string[] GuardIds =
    [
        "Metadata/Monsters/LeagueSanctum/Guards/Guard1",  // Deathly Archmage
        "Metadata/Monsters/LeagueSanctum/Guards/Guard2",  // Obsidian Sentinel
        "Metadata/Monsters/LeagueSanctum/Guards/Guard3",  // Entombing Warden
        "Metadata/Monsters/LeagueSanctum/Guards/Guard4",  // Undying Archmage
        "Metadata/Monsters/LeagueSanctum/Guards/Guard5",  // Deadly Bladedancer
        "Metadata/Monsters/LeagueSanctum/Guards/Guard6",  // Templar Marksman
        "Metadata/Monsters/LeagueSanctum/Guards/Guard7",  // Crimson Archmage
        "Metadata/Monsters/LeagueSanctum/Guards/Guard8_", // Infernal Sentinel
        "Metadata/Monsters/LeagueSanctum/Guards/Guard9",  // Masked Combatant
        "Metadata/Monsters/LeagueSanctum/Guards/Guard10", // Azure Assassin
    ];

    // Sanctum Fodder per floor theme.
    public static readonly string[][] FloorFodderIds =
    [
        // Floor 1: Archives (Cellar)
        [
            "Metadata/Monsters/LeagueSanctum/Fodder/GargoyleSmall",
            "Metadata/Monsters/LeagueSanctum/Fodder/GargoyleMedium",
            "Metadata/Monsters/LeagueSanctum/Asylum/Zombie",
            "Metadata/Monsters/LeagueSanctum/Fodder/Jaguar",
        ],
        // Floor 2: Vaults
        [
            "Metadata/Monsters/LeagueSanctum/Fodder/Titan",
            "Metadata/Monsters/LeagueSanctum/Fodder/Grotesque",
            "Metadata/Monsters/LeagueSanctum/Fodder/Lithomancer",
            "Metadata/Monsters/LeagueSanctum/Fodder/Reliquarian",
        ],
        // Floor 3: Cathedral (Nave)
        [
            "Metadata/Monsters/LeagueSanctum/Fodder/Harpy",
            "Metadata/Monsters/LeagueSanctum/Fodder/Revenant",
            "Metadata/Monsters/LeagueSanctum/Fodder/Wraith",
            "Metadata/Monsters/LeagueSanctum/Fodder/PaleElite1",
        ],
        // Floor 4: Necropolis (Crypt)
        [
            "Metadata/Monsters/LeagueSanctum/Fodder/PaleElite1",
            "Metadata/Monsters/LeagueSanctum/Fodder/PaleElite2",
            "Metadata/Monsters/LeagueSanctum/Fodder/Wraith",
            "Metadata/Monsters/LeagueSanctum/Fodder/Argus",
        ],
    ];

    static readonly string[] FloorAreaIds = ["SanctumCellar", "SanctumVaults", "SanctumNave", "SanctumCrypt"];
    static readonly string[] FloorNames = ["Sanctum Archives", "Sanctum Vaults", "Sanctum Cathedral", "Sanctum Necropolis"];

    public static void LoadGameData()
    {
        TerrainPluginId = AreaTerrainPlugins.IdOf(TerrainPluginName);
        SanctumRulesRow = FindRuleset("SanctumRules");
        SanctumAirlockRulesRow = FindRuleset("SanctumAirlockRules");
        SanctumHubRulesRow = FindRuleset("SanctumHubRules");

        FoyerAreaHash = AreaTransitionCatalog.HashOf(FoyerAreaId) ?? StashCatalog.SanctumHub;
        StartFoyerAreaHash = AreaTransitionCatalog.HashOf(StartFoyerAreaId) ?? 0;
        BeyondAreaHash = AreaTransitionCatalog.HashOf(BeyondAreaId) ?? 0;

        LoadFloors();
        LoadRoomTypes();
        LoadRooms();
        LoadPersistentEffects();
        LoadDeferredRewards();
        LoadLifeScaling();
        LoadAirlockAreas();
    }

    public static bool IsSanctumFloorArea(ushort areaHash) => FloorOfArea(areaHash) is not null;

    public static bool IsSanctumCombatArea(ushort areaHash) =>
        IsSanctumFloorArea(areaHash) || (BeyondAreaHash != 0 && areaHash == BeyondAreaHash);

    public static bool IsSanctumFoyerArea(ushort areaHash) =>
        areaHash == FoyerAreaHash || (StartFoyerAreaHash != 0 && areaHash == StartFoyerAreaHash);

    public static FloorInfo? FloorOfArea(ushort areaHash)
    {
        if (areaHash == 0) return null;
        foreach (var f in FloorArray)
            if (f.AreaHash == areaHash) return f;
        return null;
    }

    public static IReadOnlyList<RoomInfo> EncounterRoomsFor(int floor, int roomType) =>
        [.. Rooms.Where(r => r.Floor == floor && r.RoomType == roomType)];

    public static RoomInfo? RewardRoomFor(int floor, int rewardType) =>
        Rooms.FirstOrDefault(r => r.Floor == floor && r.RoomType == rewardType);

    static byte? FindRuleset(string id)
    {
        var table = ClientTables.TableOrEmpty("Rulesets");
        for (int i = 0; i < table.Count; i++)
            if (table[i].TextOrNull("Id") == id && i <= byte.MaxValue)
                return (byte)i;
        return null;
    }

    static void LoadFloors()
    {
        var list = new List<FloorInfo>();
        var table = ClientTables.TableOrEmpty("SanctumFloors");
        for (int idx = 0; idx < table.Count && idx < FloorAreaIds.Length; idx++)
        {
            var row = table[idx];
            string id = row.TextOrNull("Id") ?? FloorNames[idx];
            string areaId = FloorAreaIds[idx];
            ushort hash = AreaTransitionCatalog.HashOf(areaId) ?? 0;
            string desc = row.TextOrNull("Description") ?? "";
            list.Add(new FloorInfo(idx, id, areaId, hash, FloorNames[idx], desc));
        }
        FloorArray = [.. list];
    }

    static void LoadRoomTypes()
    {
        var map = new Dictionary<int, RoomTypeInfo>();
        var table = ClientTables.TableOrEmpty("SanctumRoomTypes");
        for (int r = 0; r < table.Count; r++)
        {
            var row = table[r];
            string id = row.TextOrNull("Id") ?? $"RoomType{r}";
            bool isReward = row.BoolOrNull("__col1") == true;
            string desc = row.TextOrNull("Description") ?? "";
            string[] names = row.Texts("__col9");
            map[r] = new RoomTypeInfo(r, id, isReward, desc, names);
        }
        RoomTypes = map;
    }

    static void LoadRooms()
    {
        var list = new List<RoomInfo>();
        var table = ClientTables.TableOrEmpty("SanctumRooms");
        for (int r = 0; r < table.Count; r++)
        {
            var row = table[r];
            string id = row.TextOrNull("Id") ?? "";
            string arm = row.TextOrNull("ArmFile") ?? "";
            int type = row.IntOrNull("RoomType") ?? 0;
            int floor = row.IntOrNull("Floor") ?? 0;
            list.Add(new RoomInfo(r, id, arm, type, floor));
        }
        Rooms = list;
    }

    static void LoadPersistentEffects()
    {
        var all = new List<PersistentEffectInfo>();
        var byRow = new Dictionary<int, PersistentEffectInfo>();
        var byId = new Dictionary<string, PersistentEffectInfo>(StringComparer.OrdinalIgnoreCase);

        var table = ClientTables.TableOrEmpty("SanctumPersistentEffects");
        for (int r = 0; r < table.Count; r++)
        {
            var row = table[r];
            string id = row.TextOrNull("Id") ?? "";
            string name = row.TextOrNull("Name") ?? id;
            int cat = row.IntOrNull("EffectCategory") ?? 0;
            int[] rawStats = row.Ints("Stats");
            uint[] statKeys = [.. rawStats.Select(s => (uint)(s + 1))]; // Stats.dat 0-based row -> 1-based Stat key
            int[] statValues = row.Ints("StatValues");
            string boonDesc = row.TextOrNull("BoonDesc") ?? "";
            string curseDesc = row.TextOrNull("CurseDesc") ?? "";
            ushort hash16 = (ushort)(row.IntOrNull("HASH16") ?? 0);

            var info = new PersistentEffectInfo(r, id, name, cat, statKeys, statValues, boonDesc, curseDesc, hash16);
            all.Add(info);
            byRow[r] = info;
            if (!string.IsNullOrEmpty(id)) byId[id] = info;
        }

        Effects = all;
        EffectsByRow = byRow;
        EffectsById = byId;
        MinorBoons = [.. all.Where(e => e.Category == CategoryMinorBoon)];
        MajorBoons = [.. all.Where(e => e.Category == CategoryMajorBoon)];
        MinorAfflictions = [.. all.Where(e => e.Category == CategoryMinorAffliction)];
        MajorAfflictions = [.. all.Where(e => e.Category == CategoryMajorAffliction)];
        Pacts = [.. all.Where(e => e.Category == CategoryPact)];
    }

    static void LoadDeferredRewards()
    {
        var baseByRow = new Dictionary<int, string>();
        var baseTable = ClientTables.TableOrEmpty("BaseItemTypes");
        for (int i = 0; i < baseTable.Count; i++)
            if (baseTable[i].TextOrNull("Id") is { Length: > 0 } id)
                baseByRow[i] = id;

        var cats = new Dictionary<int, DeferredRewardCategoryInfo>();
        var catTable = ClientTables.TableOrEmpty("SanctumDeferredRewardCategories");
        for (int r = 0; r < catTable.Count; r++)
        {
            var row = catTable[r];
            int baseRow = row.IntOrNull("Item") ?? row.IntOrNull("BaseItemType") ?? -1;
            string name = row.TextOrNull("NamePlural") ?? row.TextOrNull("Name") ?? "";
            string baseId = baseByRow.GetValueOrDefault(baseRow, "");
            cats[r] = new DeferredRewardCategoryInfo(r, baseRow, name, baseId);
        }
        DeferredCategories = cats;

        var rewards = new List<DeferredRewardInfo>();
        var rewTable = ClientTables.TableOrEmpty("SanctumDeferredRewards");
        for (int r = 0; r < rewTable.Count; r++)
        {
            var row = rewTable[r];
            string id = row.TextOrNull("Id") ?? "";
            int effectCat = row.IntOrNull("DeferralCategory") ?? row.IntOrNull("EffectCategory") ?? CategoryDeferredFloor;
            int rewardCat = row.IntOrNull("RewardCategory") ?? row.IntOrNull("__col3") ?? 0;
            int count = row.IntOrNull("Count") ?? row.IntOrNull("StackSize") ?? 1;
            rewards.Add(new DeferredRewardInfo(r, id, effectCat, rewardCat, Math.Max(1, count)));
        }
        DeferredRewards = rewards;

        // Retail's "right now" pool: the display overrides that name a currency (an item, a count and its category),
        // and the Merchant Relic purchase overrides (PurchaseRelic* rows with Item pointing to SanctumRelic*).
        var now = new List<NowRewardInfo>();
        var relicOverrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var overrides = ClientTables.TableOrEmpty("SanctumSelectionDisplayOverride");
        for (int r = 0; r < overrides.Count; r++)
        {
            var row = overrides[r];
            if (row.IntOrNull("Item") is int itemRow && baseByRow.TryGetValue(itemRow, out var itemBaseId)
                && itemBaseId.StartsWith("Metadata/Items/Relics/SanctumRelic", StringComparison.OrdinalIgnoreCase))
            {
                relicOverrides.TryAdd(itemBaseId, r);
            }
            if (row.IntOrNull("RewardCategory") is not int category || row.IntOrNull("Count") is not int count || count <= 0) continue;
            if (!cats.ContainsKey(category)) continue;
            now.Add(new NowRewardInfo(r, row.TextOrNull("Id") ?? "", category, count));
        }
        NowRewards = now;
        RelicPurchaseOverrides = relicOverrides;

        var cellFlags = new Dictionary<(int X, int Y), int>();
        var layout = ClientTables.TableOrEmpty("RelicInventoryLayout");
        for (int r = 0; r < layout.Count; r++)
        {
            var row = layout[r];
            if (row.IntOrNull("__col0") is int x && row.IntOrNull("__col1") is int y && row.IntOrNull("__col2") is int flag)
                cellFlags[(x, y)] = flag;
        }
        RelicAltarCellFlags = cellFlags;
    }

    static void LoadLifeScaling()
    {
        var life = new Dictionary<int, int>();
        var lifeTable = ClientTables.TableOrEmpty("SanctumLifeScalingPerLevel");
        for (int r = 0; r < lifeTable.Count; r++)
        {
            var row = lifeTable[r];
            int level = row.IntOrNull("Level") ?? row.IntOrNull("__col0") ?? (r + 1);
            int pct = row.IntOrNull("Life") ?? row.IntOrNull("__col1") ?? 0;
            life[level] = pct;
        }
        LifeScalingByLevel = life;

        var fodder = new Dictionary<int, int>();
        var fodderTable = ClientTables.TableOrEmpty("SanctumFodderLifeScalingPerLevel");
        for (int r = 0; r < fodderTable.Count; r++)
        {
            var row = fodderTable[r];
            int level = row.IntOrNull("Level") ?? row.IntOrNull("__col0") ?? (r + 1);
            int pct = row.IntOrNull("Life") ?? row.IntOrNull("__col1") ?? 0;
            fodder[level] = pct;
        }
        FodderLifeScalingByLevel = fodder;
    }

}

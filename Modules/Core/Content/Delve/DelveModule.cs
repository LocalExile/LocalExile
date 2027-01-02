using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using GameServer.Core;
using GameServer.Storage;

namespace GameServer.Modules.Delve;

/// <summary>Delve: the Crawler and the Voltaxic Generator in the Azurite Mine Encampment, the chart, Niko's options, the equipment
/// upgrades, account checkpoints and route trips. Darkness and biome-specific encounter scripts remain partial.</summary>
public sealed partial class DelveModule : IModule
{
    // Delve intro rows whose only client condition is the hub area kind (__col29=37), which the server does not mirror.
    static readonly HashSet<int> DelveIntroAutoRows = [1747, 1752, 1754, 1755];
    const string NikoEnoughSulphiteFlag = "NikoHaveEnoughSulphite",
        EnteredDelveMineFlag = "EnteredDelveMine",
        DelveInProgressFlag = "DelveInProgress",
        DelvePathCompleteFlag = "DelvePathComplete",
        DelveEncounterStartedFlag = "DelveEncounterStarted",
        NikoMissionReceivedFlag = "NikoMission-Received",
        NikoMissionCompleteFlag = "NikoMission-Complete",
        NikoMissionFailedFlag = "NikoMission-Failed";

    static (ushort NpcRow, ushort AudioRow)? NikoFindFirstOreAudio, NikoFirstOreFoundAudio,
        NikoClaimOreAudio, NikoFullGeneratorAudio;

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadDelveModuleData()
    {
        NikoFindFirstOreAudio = NikoFirstOreFoundAudio = NikoClaimOreAudio = NikoFullGeneratorAudio = null;
        foreach (var row in ClientTables.TableOrEmpty("NPCTextAudio"))
        {
            string? id = row.TextOrNull("Id");
            if (id is not ("NikoFindFirstOre" or "NikoFirstOreFound" or "NikoClaimOreFirstRandom" or "NikoFullGeneratorFirstRandom"))
                continue;
            int[] npcs = row.Ints("NPCs");
            if (npcs.Length == 0 || npcs[0] is < 0 or > ushort.MaxValue || row.Index is < 0 or > ushort.MaxValue) continue;
            var entry = ((ushort)npcs[0], (ushort)row.Index);
            switch (id)
            {
                case "NikoFindFirstOre": NikoFindFirstOreAudio = entry; break;
                case "NikoFirstOreFound": NikoFirstOreFoundAudio = entry; break;
                case "NikoClaimOreFirstRandom": NikoClaimOreAudio = entry; break;
                case "NikoFullGeneratorFirstRandom": NikoFullGeneratorAudio = entry; break;
            }
        }
    }

    /// <summary>The Azurite Mine Encampment (<c>WorldAreas</c> Delve_Hub).</summary>
    public const ushort Hub = 0x8b9b;
    const string HubId = "Delve_Hub";
    static readonly string[] DelveFlareDurationInputs = ["base_sec", "inc_pct"];
    static readonly string[] DelveDynamiteDamageInputs = ["inc_pct"];
    const string MineId = "Delve_Main";
    const string NikoNpc = "Metadata/NPC/League/Delve/DelveMiner";
    static readonly TownNpcs.Town HighgateAct4 = TownWith(0xb63e, new TownNpcs.Line(NikoNpc, 139, 361, 1.11794f));
    static readonly TownNpcs.Town HighgateAct9 = TownWith(0x23f3, new TownNpcs.Line(NikoNpc, 164, 231, 1.00123f));
    static readonly TownNpcs.Town Oriath = TownWith(0xf580, new TownNpcs.Line(NikoNpc, 321, 433, -0.598538f));
    static readonly TownNpcs.Town KaruiShores = TownWith(0xb4e7, new TownNpcs.Line(NikoNpc, 636, 545, -0.983783f));

    static TownNpcs.Town TownWith(ushort area, params TownNpcs.Line[] lines)
    {
        var town = TownNpcs.Of(area)!;
        return new(area, town.AreaId, town.Parts[0].Room, lines);
    }

    static IReadOnlyList<NpcCatalog.Placement> ExtraTownNpcs(Player player)
    {
        var town = player.Layout.Hash switch
        {
            0xb63e => HighgateAct4,
            0x23f3 => HighgateAct9,
            0xf580 => Oriath,
            0xb4e7 => KaruiShores,
            _ => null,
        };
        return town is null ? [] : town.Placements(player.Seed, rooms: player.Layout.Level?.Rooms);
    }
    /// <summary>Where a module saves the league account's equipment and sulphite.</summary>
    public const string EquipmentKey = "delve", SulphiteKey = "delve.sulphite", DepthKey = "delve.depth", ReturnAreaKey = "delve.return";

    /// <summary>Where the Crawler stands in the encampment, on the rails by the mine entrance, and its facing
    /// (placed live with /delve_crawler 408 310 90, 2026-10-30).</summary>
    static readonly (int X, int Y) CrawlerAt = (408, 310);
    const float CrawlerRotation = MathF.PI / 2;
    // hub.arm: console (337,307), room origin (69,69), size621, orientation3 => (376,352).
    static readonly (int X, int Y) GeneratorAt = (376, 352);
    /// <summary>How far the Crawler's walk blockers stand from its middle along its length (cells).</summary>
    const int CrawlerHalfLength = 6;
    const int ObjectReach = WalkBlockerObject.Size - 1; // Positioned object_size 5 is stored as radius 4.

    sealed class State
    {
        public volatile uint Crawler;
        public byte? CrawlerMinimapIndex;
        public uint CrawlerLight;
        public (int X, int Y) CrawlerCell;
        public readonly List<uint> Blockers = [];
        public readonly List<uint> Attachments = [];
        public uint Generator;
        public bool GeneratorOpen;
        public (int X, int Y) GeneratorCell = GeneratorAt;
        public uint HubViewer;
        public (int X, int Y) HubViewerCell = (379, 310);
        public uint Exclamation;
        public uint MinerHubNpc, MinerMineNpc;
        public readonly Dictionary<uint, (int X, int Y, bool IsNode)> MineNodes = [];
        public uint AzuriteController, AzuriteNode;
        public (int X, int Y) AzuriteControllerCell;
        public readonly List<uint> AzuriteSpawners = [];
        public readonly List<uint> AzuriteVeins = [];
        public int AzuriteState;
        public float CrawlerLightRadius = 60;
        public DelveJourney? Journey;
        public VaultEncounter? Vault;
        public volatile uint StartTrigger;
        public int StartTriggerGen;
        public (int X, int Y)? StartTriggerAt;
        public bool GaugePending = true;
        public uint DestinationLight;
        public uint CompletionEffect;
        public volatile bool ResetNeeded;
        public uint[] DiscardMonsters = [], DiscardObjects = [];
        public uint[] PendingAbortMonsters = [], PendingAbortObjects = [];
        public readonly List<uint> Trail = [];

        public bool PublishingIntroAzurite;
        public readonly List<(uint Id, int X, int Y, uint Value, bool IsIntro)> AzuriteShards = [];
        public readonly List<(uint Id, double FinishAt)> CollectingAzuriteShards = [];
        public readonly List<uint> ActiveFlares = [];
        public readonly object LightLock = new();
        public readonly Dictionary<uint, (int X, int Y)> TrailLights = [];
        public readonly Dictionary<uint, (int X, int Y)> FlareLights = [];
        public (int CrawlerRadius, int FlareRadius, int DarknessResistancePct)? LightStats;
        public int? LightDepth;
        public int LightVersion;
        public readonly Dictionary<uint, uint> LitMonsters = [];
        public readonly HashSet<uint> DarkImmuneMonsters = [];
        public uint PlayerLightSource;
        public int DarknessStacks;
        public double DarknessClock, DarknessCarry;
        public DelveRailRoute? Rail;
        public bool RailUnavailable;
        public int TravelInFlight;
        /// <summary>What the next Delve chart (S→C 0x240) carries; /delve_chart sets it (one cell at 0, 0 by default).</summary>
        public (uint A, ushort B, List<InstanceDelve.Cell> Cells)? ChartProbe;
    }

    readonly ConditionalWeakTable<IPlayer, State> _states = new();
    readonly ConcurrentDictionary<string, (ushort Area, ulong Instance)> _lastWorldArea = new(Saves.SaveNames);

    /// <summary>Only towns, the player's own hideout, and waypoint campaign areas can be saved as a Delve return
    /// destination — never maps, pinnacle boss recipes, Labyrinth areas, Delve areas, or another player's hideout.</summary>
    public static bool IsReturnableArea(Player player, ushort areaHash)
    {
        if (areaHash is 0 or Hub or InstanceDelve.MineArea) return false;
        return global::Game.IsReturnableWorldArea(player, areaHash);
    }

    public void RememberReturnArea(Player player, ushort areaHash, ulong instanceId = 0)
    {
        if (!IsReturnableArea(player, areaHash)) return;
        _lastWorldArea[CharacterName(player)] = (areaHash, instanceId);
        WorldOf(player).CharacterData.Change(ReturnAreaKey, _ => areaHash.ToString());
    }

    public (ushort Area, ulong Instance) ResolveReturnTarget(Player player)
    {
        (ushort Area, ulong Instance)? recent = _lastWorldArea.TryGetValue(CharacterName(player), out var r) ? r : null;
        ushort? saved = ushort.TryParse(WorldOf(player).CharacterData.Get(ReturnAreaKey), out ushort s) ? s : null;
        return global::Game.ResolveReturnWorldArea(player, recent, saved);
    }

    const string GeneratorWindowOwner = "delve-generator";

    static void ScheduleDelveTravel(IModuleContext module, Player player, State state, string label, Func<Task> work)
    {
        if (!player.Frames.Running) return;
        if (Interlocked.CompareExchange(ref state.TravelInFlight, 1, 0) != 0) return;
        var area = player.Area;
        var instance = player.Instance;
        async Task Run()
        {
            try
            {
                if (!player.Area.Owned
                    || !module.Lifetime.IsActive || !player.Frames.Running || player.Closed || player.LeavingArea
                    || player.PendingTransfer is not null || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded
                    || !ReferenceEquals(player.Area, area) || !ReferenceEquals(player.Instance, instance)) return;
                await work();
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
            catch (Exception ex) { module.Log($"Delve {label} failed: {GameServer.Core.Diagnostics.ServerLog.Describe(ex)}"); }
            finally { Volatile.Write(ref state.TravelInFlight, 0); }
        }
        _ = player.Frames.Run(Run);
    }

    async Task VisitMineEncampment(IModuleContext module, Player player, string why)
    {
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) return;
        var modPlayer = PlayerOf(player);
        if (player.Layout.Hash == InstanceDelve.MineArea)
        {
            var state = StateFor(modPlayer);
            ScheduleDelveTravel(module, player, state, "hub return",
                () => LocalDelveTeleport(module, player, DelveHubArrival(player), why, actionToken: null, freezeActions: true));
            return;
        }
        if (!player.Character.LeagueQuestFlags.Contains(Quests.League.NikoHaveMinedSulphite))
        {
            await modPlayer.Tell("You must complete Niko's quests to unlock the Mine Encampment.");
            return;
        }
        if (player.Layout.Hash == Hub) return;
        // Delve_Main is the only mine area now: Hub is its sub-area 1. Move preparation off OnClientMessages and run
        // terrain generation on the thread pool so cold builds do not stall the area's frame driver or keepalives.
        var transferState = StateFor(modPlayer);
        var entryArea = player.Area;
        var entryInstance = player.Instance;
        ScheduleDelveTravel(module, player, transferState, "encampment entry", async () =>
        {
            var mine = Mine(module, modPlayer);
            byte level = DelveMine.MonsterLevel(mine.Current.Depth);
            var savedCandidate = mine.Pending is null && mine.LastScene is { Terrain: { } saved, SceneSeed: > 0 } scene
                ? (scene.SceneSeed, saved) : ((uint Seed, byte[] Terrain)?)null;
            uint seed = await Task.Run(() =>
            {
                if (savedCandidate is { } sc && ServerLevels.PrepareOrReuseDelve(sc.Seed, level, DelveTerrain.NormalizeFeatureFlags(sc.Terrain)))
                    return sc.Seed;
                return ServerLevels.PrepareOrReuseDelve(1, level, DelveTerrain.InitialWindow(mine)) ? 1u : 0u;
            });
            if (!player.Area.Owned || !module.Lifetime.IsActive || !player.Frames.Running || player.Closed || player.LeavingArea
                || player.PendingTransfer is not null || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded
                || !ReferenceEquals(player.Area, entryArea) || !ReferenceEquals(player.Instance, entryInstance)) return;
            if (seed == 0)
            {
                await modPlayer.Tell("The Mine Encampment could not be prepared right now.");
                return;
            }
            RememberReturnArea(player, player.Layout.Hash, player.InstanceNumber);
            await ChangeArea(player, new PendingTransfer(InstanceDelve.MineArea, 0, true, AtWaypoint: true)
                { Seed = seed, TransitionType = InstanceTransfer.TransitionWaypoint }, why);
        });
    }

    /// <summary>The account's Delve mine, parsed without the route cleanup side effects.</summary>
    static DelveMine MineOf(IPlayer player) => DelveMine.Load(WorldOf(player).AccountData);

    /// <summary>The account's equipment, in the league.</summary>
    public static DelveProgress Equipment(ISavedData account) =>
        account.Get(EquipmentKey) is { } text ? JsonSerializer.Deserialize<DelveProgress>(text, Json) ?? new() : new();

    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Changes the equipment; a null result changes nothing.</summary>
    public static bool ChangeEquipment(ISavedData account, Func<DelveProgress, DelveProgress?> change) => account.Change(EquipmentKey, text =>
        change(text is null ? new() : JsonSerializer.Deserialize<DelveProgress>(text, Json) ?? new()) is { } next ? JsonSerializer.Serialize(next, Json) : null);

    static ISavedData SulphiteAccount(Player player, IPlayerWorld world)
    {
        var account = world.AccountData;
        if (account.Get(SulphiteKey) is not null) return account;
        account.Change(SulphiteKey, old =>
        {
            if (old is not null) return null;
            static ushort Read(string? value) => ushort.TryParse(value, out ushort balance) ? balance : (ushort)0;
            long amount = Read(world.CharacterData.Get(SulphiteKey));
            if (player.Character.Account is { } accountName && player.Character.League is { } league)
            {
                var store = new SqliteAccountStore(Saves.Db);
                if (store.FindAccount(accountName) is { } owner)
                    foreach (var character in store.CharactersOf(owner.Id))
                        if (string.Equals(character.League, league, StringComparison.OrdinalIgnoreCase)
                            && !Saves.SaveNames.Equals(character.Name, CharacterName(player)))
                            amount += Read(CharacterSaves.ModuleData(character.Name, SulphiteKey));
            }
            return Math.Min(amount, Capacity(world)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
        return account;
    }

    static ushort Sulphite(Player player, IPlayerWorld world) =>
        ushort.TryParse(SulphiteAccount(player, world).Get(SulphiteKey), out ushort amount) ? amount : (ushort)0;

    /// <summary>Credits bonus Sulphite (e.g. <c>Sulphite Infusion</c> on map boss kill) capped by the player's Sulphite capacity.</summary>
    public static async Task GrantBonusSulphite(Player player, int amount, string reason)
    {
        if (amount <= 0) return;
        var (before, after) = CreditBonusSulphite(player, amount);
        if (after > before)
            await PlayerOf(player).Send(InstanceDelve.SulphiteChanged(before, after), $"{reason}: {before} -> {after}");
    }

    static (ushort Before, ushort After) CreditBonusSulphite(Player player, int amount)
    {
        var world = WorldOf(player);
        ushort before = 0, after = 0;
        Saves.Atomically(() =>
        {
            SulphiteAccount(player, world).Change(SulphiteKey, old =>
            {
                before = ushort.TryParse(old, out var n) ? n : (ushort)0;
                after = MapSulphite.Credit(before, amount, Capacity(world));
                return after.ToString(System.Globalization.CultureInfo.InvariantCulture);
            });
            return true;
        });
        return (before, after);
    }

    static async Task GrantSulphiteInfusionOnMapCompleted(Player player)
    {
        if (player.Instance is null || global::Game.MapRunOf(player) is not { Atlas: true } run
            || global::Game.MapModsOf(player) is not { } mods)
            return;
        int yield = AtlasKeystoneMechanics.SulphiteInfusionYield(run.Area.Tier, mods.Stats);
        if (yield <= 0) return;
        string accountKey = player.Character.Account ?? CharacterName(player);
        if (!player.Instance.SetState($"delve.sulphiteInfusion.granted.{accountKey}")) return;
        await GrantBonusSulphite(player, yield, "Sulphite Infusion");
    }

    static int ReadSavedDepth(IPlayerWorld world, string? characterName = null, string? league = null)
    {
        if (int.TryParse(world.AccountData.Get(DepthKey), out int acc)) return acc;
        return characterName is { Length: > 0 } ch
            ? ReadBestLegacyDepth(ch, league)
            : int.TryParse(world.CharacterData.Get(DepthKey), out int c) ? c : 0;
    }

    static int ReadBestLegacyDepth(string characterName, string? league)
    {
        if (!Saves.IsOpen) return 0;
        int best = int.TryParse(CharacterSaves.ModuleData(characterName, DepthKey), out int c) ? c : 0;
        foreach (string chName in global::Game.SameLeagueAccountCharacters(characterName, league))
            if (int.TryParse(CharacterSaves.ModuleData(chName, DepthKey), out int d) && d > best) best = d;
        return best;
    }

    static int ReadSavedDepthForCharacter(string characterName, string? league = null)
    {
        string? resolvedLeague = league;
        if (Saves.IsOpen && CharacterSaves.AccountOf(characterName) is { Length: > 0 } acc)
        {
            if (CharacterSaves.LookupCharacter(characterName)?.League is { Length: > 0 } ownerLeague)
                resolvedLeague = ownerLeague;
            if (resolvedLeague is { Length: > 0 } lg)
            {
                var raw = AccountStash.For(AccountStash.Key(acc, lg), global::Game.ItemsForLeague(lg)).ModuleData(DepthKey);
                if (int.TryParse(raw, out int ad)) return ad;
            }
        }
        return ReadBestLegacyDepth(characterName, resolvedLeague);
    }

    static void RecordDeepestDepth(IPlayerWorld world, int depth, string? characterName = null, string? league = null)
    {
        int legacy = int.TryParse(world.AccountData.Get(DepthKey), out _)
            ? 0
            : characterName is { Length: > 0 } ch
                ? ReadBestLegacyDepth(ch, league)
                : int.TryParse(world.CharacterData.Get(DepthKey), out int c) ? c : 0;
        RecordDeepestDepthWithLegacy(world, depth, legacy);
    }

    static void RecordDeepestDepthWithLegacy(IPlayerWorld world, int depth, int legacy) =>
        world.AccountData.Change(DepthKey, text =>
        {
            bool hasCurrent = int.TryParse(text, out int deepest);
            int baseline = hasCurrent ? deepest : 0;
            int next = Math.Max(Math.Max(baseline, legacy), depth);
            if (hasCurrent && next <= deepest) return null;
            if (!hasCurrent && next <= 0) return null;
            return next.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });

    static byte[] DelveData(IPlayer player, byte flag = 0)
    {
        var p = PlayerOf(player);
        var world = WorldOf(player);
        var equipment = Equipment(world.AccountData);
        var mine = DelveMine.Load(world.AccountData);
        var current = mine.Current;
        int savedDepth = ReadSavedDepth(world, CharacterName(p), p.Character.League);
        int maxOpened = mine.Opened.Count > 0 ? mine.Opened.Max(p => p.Depth) : 0;
        ushort deepest = (ushort)Math.Clamp(Math.Max(savedDepth, maxOpened), 0, ushort.MaxValue);
        ushort mineshaft = (ushort)Math.Clamp(mine.NikoDepth, 0, ushort.MaxValue);
        return InstanceDelve.DelveData(Sulphite(PlayerOf(player), world), equipment.Azurite, equipment.Flares, equipment.Dynamite, equipment.Upgrades,
            (short)Math.Clamp(current.X, short.MinValue, short.MaxValue), (ushort)Math.Clamp(current.Y, 0, ushort.MaxValue),
            deepestDepth: deepest, mineshaftDepth: mineshaft, soloDepth: deepest, flag: flag);
    }

    static int[] _dynamiteRarityPcts = [100, 30, 15, 3];

    static void LoadDynamiteDamagePcts()
    {
        if (!ClientTables.Has("DelveDynamite")) return;
        foreach (var row in ClientTables.Table("DelveDynamite"))
        {
            if (row.IntOrNull("__col4") is int normal and > 0
                && row.IntOrNull("__col5") is int magic and > 0
                && row.IntOrNull("__col6") is int rare and > 0
                && row.IntOrNull("__col7") is int unique and > 0)
            {
                _dynamiteRarityPcts = [normal, magic, rare, unique];
                return;
            }
        }
    }

    /// <summary>This module's game data, built in a fixed order when it loads: before the Gateway listens, as the
    /// Gateway's own (WorldLoader). Tests that use the module call it once.</summary>
    public static void LoadData()
    {
        LoadDelveModuleData();
        LoadDelveRoutesData();
        DelveEquipment.LoadDelveProgressData();
        LoadDynamiteDamagePcts();
    }

    static VendorStock.Window OpenAzuriteShop(VendorStock.NpcWindowContext ctx)
    {
        int depth = ReadSavedDepthForCharacter(ctx.Character, ctx.League);
        var stock = new List<(Item Item, int Price)>();
        int total = 0;
        (Item Item, int Price)? fossil = null;
        var random = new Random(depth);
        foreach (var row in ClientTables.TableOrEmpty("DelveAzuriteShop"))
        {
            if (row.IntOrNull("MinDepth") > depth || row.IntOrNull("Cost") is not int price || price <= 0
                || row.IntOrNull("BaseItemTypesKey") is not int key || ctx.Items.Row(key) is not { Supported: true } type
                || row.IntOrNull("SpawnWeight") is not int weight || weight <= 0) continue;
            var entry = (ItemCatalog.Create(type), price);
            if (row.IntOrNull("IsResonator") == 1) stock.Add(entry);
            else if (random.Next(total += weight) < weight) fossil = entry;
        }
        if (fossil is { } rare) stock.Add(rare);
        var prices = new Dictionary<uint, uint>();
        var tabs = new List<NpcShops.ShopTab>();
        foreach (var group in stock.GroupBy(o => o.Price))
        {
            var page = new List<InventoryItem>();
            foreach (var offer in group)
            {
                uint id = ctx.NextId();
                page.Add(new(id, (byte)(page.Count * 2), 0, offer.Item));
                prices[id] = (uint)offer.Price;
            }
            tabs.Add(new($"{group.Key} Azurite", page));
        }
        return new(tabs, VendorStock.Key(ctx.Npc, ctx.League), [], Labelled: true)
        {
            PayResource = (player, id) => prices.TryGetValue(id, out uint cost) &&
                ChangeEquipment(WorldOf(player).AccountData, p => p.Azurite >= cost ? p with { Azurite = p.Azurite - cost } : null),
            RefreshBalance = async player =>
            {
                var modPlayer = PlayerOf(player);
                await modPlayer.Send(InstanceDelve.AzuriteChanged(Equipment(WorldOf(player).AccountData).Azurite), "Niko purchase");
                await SyncNikoAzuriteFlag(modPlayer);
            },
        };
    }

    static async Task SyncNikoAzuriteFlag(IPlayer modPlayer)
    {
        var player = PlayerOf(modPlayer);
        bool enough = Equipment(WorldOf(modPlayer).AccountData).Azurite >= AzuriteNiko.Value;
        if (enough && !player.Character.HasQuestFlag("NikoHaveEnoughAzurite"))
            await SetQuestFlags(player, ["NikoHaveEnoughAzurite"]);
        else if (!enough && player.Character.HasQuestFlag("NikoHaveEnoughAzurite"))
            await SetQuestFlags(player, ["NikoHaveEnoughAzurite"], on: false);
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        DelveRailRoute.Warmup();
        module.Lifetime.Own(VendorStock.Provide(module.Manifest.Id, "Metadata/NPC/League/Delve/DelveMinerHub", OpenAzuriteShop));
        GameEvents.NpcQuestConversation.Add(module.Manifest.Id, async (player, id, npc) =>
        {
            if (npc.Npc.Id is not ("Metadata/NPC/League/Delve/DelveMinerHub" or "Metadata/NPC/League/Delve/DelveMinerMine"))
                return null;
            var flags = Quests.Names(PlayerQuestFlags(player));
            var leagueFlags = new HashSet<int>(player.Character.LeagueQuestFlags);
            var next = Npcs.NextConversationOf(npc.Npc, flags, player.AutomaticNpcTalkRows, leagueFlags, player.Pools.Level,
                item => ItemsFor(player).Row(item) is { } type
                    && (ItemsOf(player).Items(PlayerInventories.MainInventory).Any(i => i.Item.TypeHash == type.Hash)
                        || ItemsOf(player).Items(PlayerInventories.ExpandedInventory).Any(i => i.Item.TypeHash == type.Hash)),
                DelveIntroAutoRows);
            if (next is null) return false;
            player.AutomaticNpcTalkRows.Add(next.Row);
            await global::Game.ExecuteQuestConversation(player, id, npc, next, onClick: !player.InNpcTalk);
            lock (player.Npcs) return player.InNpcTalk || player.NpcRewardOffer is not null || player.TalkingTo != id;
        });
        module.Lifetime.Own(DelveRailRoute.ForgetOnUnload());
        module.Lifetime.Own(new DarknessCleanup(ClearDarknessOnUnload));
        module.Lifetime.Own(module.Lifetime.Stopping.Register(KeepScenes));
        module.Lifetime.Own(AreaTransitionCatalog.RegisterLayoutTransitionHook(module.Manifest.Id, HandleDelveAreaTransitions));
        module.Lifetime.Own(new DarknessCleanup(() => _charactersWithoutPendingIntro.Clear()));
        RegisterSulphite(module);
        RegisterTrips(module);
        GameEvents.NpcUsesLeagueFlags.Add(module.Manifest.Id, (_, npc) =>
            npc.Id.StartsWith("Metadata/NPC/League/Delve/", StringComparison.Ordinal));
        GameEvents.ExtraTownNpcs.Add(module.Manifest.Id, ExtraTownNpcs);
        GameEvents.PortalBlocked.Add(module.Manifest.Id, player => player.Layout.Id is MineId or HubId);
        GameEvents.CheckpointResurrectBlocked.Add(module.Manifest.Id, player => player.Layout.Id == MineId);
        GameEvents.ResurrectDestination.Add(module.Manifest.Id, (player, _) =>
            player.Layout.Id == MineId
                ? new PendingTransfer(InstanceDelve.MineArea, player.InstanceNumber, false, ArriveAt: DelveHubArrival(player))
                    { TransitionType = InstanceTransfer.TransitionWaypoint }
                : null);
        GameEvents.AreaQuestFlags.Add(module.Manifest.Id, player =>
            player.Layout.Id == HubId || (player.Layout.Id == MineId && InDelveHubSubArea(player))
                ? ["ThisIsMyHideout"] : []);
        GameEvents.Packet(InstanceWaypoints.VisitDelveHubId).Add(module.Manifest.Id, async (player, _) =>
        {
            await VisitMineEncampment(module, player, "World panel Mine Encampment pin");
            return true;
        });
        GameEvents.Packet(InstanceItems.CommandId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (InstanceItems.ReadCommand(bytes).Id != InstanceItems.WarpToDelveHubCommand) return false;
            await VisitMineEncampment(module, player, "/delve");
            return true;
        });
        // The gauge and Subterranean Chart read sulphite from 0x0228 in Delve areas and hideouts.
        GameEvents.EnterMessages.Add(module.Manifest.Id, player =>
        {
            var modPlayer = PlayerOf(player);
            bool inDelve = modPlayer.AreaId.StartsWith("Delve", StringComparison.Ordinal);
            bool inHideout = HideoutCatalog.ByArea(player.Layout.Hash) is not null;
            if (!inDelve && !inHideout) return [];
            if (inDelve && modPlayer.AreaId == MineId)
            {
                byte areaLevel = MineLevel(module, modPlayer);
                return [
                    ($"0x015b Delve map overlay area level {areaLevel}", InstanceProtocol.MapOverlayNotice(areaLevel)),
                    ("0x0228 Delve resources and equipment", DelveData(modPlayer)),
                ];
            }
            return [("0x0228 Delve resources and equipment", DelveData(modPlayer))];
        });
        // Grant built-in Delve Flare and Dynamite skills to the Actor skill list in Delve_Main so 3.29 HUD buttons
        // (FUN_1401de970 / FUN_1401dd860) show and hotkeys emit C→S 0x0190 with 0x8300 / 0x8b00.
        GameEvents.GrantedSkills.Add(module.Manifest.Id, player =>
        {
            if (player.Layout.Id != MineId) return [];
            var skills = SkillsFor(player);
            List<GrantedSkill> extra = [];
            if (skills.Find(InstanceDelve.ThrowFlareSkillId, "Flare", 1) is { } flare) extra.Add(flare);
            if (skills.Find(InstanceDelve.ThrowDynamiteSkillId, "Dynamite", 1) is { } dynamite) extra.Add(dynamite);
            return extra;
        });
        GameEvents.Packet(InstanceProtocol.UseInstantSkillAtLocationId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (player.Layout.Hash != InstanceDelve.MineArea || bytes.Length < 12) return false;
            var (x, y, skill) = InstanceProtocol.ReadUseInstantSkillAtLocation(bytes);
            if (skill is not (InstanceDelve.ThrowFlareSkillId or InstanceDelve.ThrowDynamiteSkillId)) return false;
            await HandleDelveEquipmentThrow(module, player, skill == InstanceDelve.ThrowFlareSkillId, ((int)x, (int)y));
            return true;
        });
        // A lockstep client (the real 3.29 client) sends the Delve HUD's Flare/Dynamite buttons as 0x018e skill
        // presses, not as the predictive-client 0x0190 message above.
        GameEvents.LockstepBuiltinSkill.Add(module.Manifest.Id, async (player, skill, x, y) =>
        {
            if (player.Layout.Hash != InstanceDelve.MineArea
                || skill is not (InstanceDelve.ThrowFlareSkillId or InstanceDelve.ThrowDynamiteSkillId)) return;
            await HandleDelveEquipmentThrow(module, player, skill == InstanceDelve.ThrowFlareSkillId, (x, y));
        });
        GameEvents.AreaTick.Add(module.Manifest.Id, player =>
            player.Layout.Id == MineId ? StepDarkness : null);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, why) =>
        {
            if (why == "disconnected") _lastWorldArea.TryRemove(CharacterName(player), out _);
            if (_states.TryGetValue(PlayerOf(player), out var st))
            {
                st.GeneratorOpen = false;
                ClearDarkness(player, st);
            }
            return Task.CompletedTask;
        });
        GameEvents.AreaHeader.Add(module.Manifest.Id, player =>
        {
            var modPlayer = PlayerOf(player);
            string character = CharacterName(player);
            switch (modPlayer.AreaId)
            {
                case "Delve_Main":
                    if (player.CameFrom is ushort fromMine and not 0)
                        RememberReturnArea(player, fromMine,
                            _lastWorldArea.TryGetValue(character, out var prevMine) && prevMine.Area == fromMine ? prevMine.Instance : 0);
                    player.ReturnAreaHash = ResolveReturnTarget(player).Area;
                    return MineHeader(module, modPlayer);
                case HubId:
                    if (player.CameFrom is ushort fromHub and not 0)
                        RememberReturnArea(player, fromHub,
                            _lastWorldArea.TryGetValue(character, out var prevHub) && prevHub.Area == fromHub ? prevHub.Instance : 0);
                    else if (_lastWorldArea.TryGetValue(character, out var recent))
                        RememberReturnArea(player, recent.Area, recent.Instance);
                    return new AreaHeader(null, [2]);
                default:
                    if (IsReturnableArea(player, player.Layout.Hash))
                        _lastWorldArea[character] = (player.Layout.Hash, player.InstanceNumber);
                    return null;
            }
        });
        GameEvents.Stats.Add(module.Manifest.Id, (Action<StatSheet>)(sheet =>
        {
            foreach (var (key, value) in DelveEquipment.Stats(Equipment(WorldOf(sheet.ModPlayer).AccountData)))
                if (key == Stat.DelveSulphiteCapacity || sheet.ModPlayer.AreaId.StartsWith("Delve", StringComparison.Ordinal)) sheet.Add(key, value);
        }));
        GameEvents.MapCompleted.Add(module.Manifest.Id, GrantSulphiteInfusionOnMapCompleted);
        GameEvents.AreaTick.Add(module.Manifest.Id, start => !start.Layout.Id.StartsWith("Delve", StringComparison.Ordinal) ? null : async (player, _) =>
        {
            if (!player.Connection.PlayerSent || player.LeavingArea || player.Closed) return;
            var modPlayer = PlayerOf(player);
            var state = StateFor(modPlayer);
            if (!state.GaugePending) return;
            state.GaugePending = false;
            try { await RefreshGauge(modPlayer, WorldOf(modPlayer)); }
            catch { state.GaugePending = true; throw; }
        });
        // The Crawler and the Generator are each player's own (their Delve state): theirs alone to see.
        GameEvents.PlayerEntered.Add(module.Manifest.Id, async player =>
        {
            var modPlayer = PlayerOf(player);
            if (modPlayer.AreaId is HubId or "Delve_Main")
            {
                List<string>? enterFlags = null;
                if (!player.Character.HasQuestFlag("DelveOwner")) (enterFlags ??= []).Add("DelveOwner");
                if (modPlayer.AreaId == "Delve_Main" && !ClientHasQuestFlag(player, EnteredDelveMineFlag))
                    (enterFlags ??= []).Add(EnteredDelveMineFlag);
                if (Sulphite(player, WorldOf(modPlayer)) >= DelveMine.FirstDepthCost && !player.Character.HasQuestFlag(NikoEnoughSulphiteFlag))
                    (enterFlags ??= []).Add(NikoEnoughSulphiteFlag);
                if (enterFlags is not null) await SetQuestFlags(player, enterFlags);
                await SyncNikoAzuriteFlag(modPlayer);
            }
            if (modPlayer.AreaId is HubId or "Delve_Main" && !player.Character.LeagueQuestFlags.Contains(Quests.League.VisitedDelveMine))
                await SetLeagueQuestFlags(player, [Quests.League.VisitedDelveMine]);
            var state = StateFor(modPlayer);
            state.GaugePending = true;
            Program.ViewOf.Value = player;
            try
            {
                if (modPlayer.AreaId == HubId)
                {
                    await SpawnCrawler(module, modPlayer);
                    await SpawnGenerator(module, modPlayer);
                }
                else if (modPlayer.AreaId == MineId)
                {
                    ResetSceneRefs(state);
                    await SpawnHubEntities(module, player, state);
                    await SpawnGenerator(module, modPlayer);
                    await SpawnMineEntities(module, player, state);
                    await CreateWalls(player);
                    await EnsureAzuriteOneQ(module, modPlayer, state, reset: false);
                    await SyncExclamation(modPlayer, state);
                }
            }
            finally { Program.ViewOf.Value = null; }
            await StartPendingTrip(module, modPlayer);
        });
        GameEvents.ObjectUse.Add(module.Manifest.Id, async (player, use, at) =>
        {
            if (!_states.TryGetValue(PlayerOf(player), out var state)) return false;
            var world = WorldOf(PlayerOf(player));
            if (player.Layout.Id == MineId
                && player.Layout.AreaTransitions.FirstOrDefault(t => t.Id == use.TargetId).Transition is { Model: { } model } gate
                && (model.Contains("foothills_DelveEntrance01", StringComparison.OrdinalIgnoreCase)
                    || model.Contains("delvemine_areatransition", StringComparison.OrdinalIgnoreCase)))
            {
                if (await world.WalkUpTo(gate.GridX, gate.GridY, ObjectReach, at) && module.Lifetime.IsActive && Current(player)
                    && player.PendingTransfer is null && player.PlayerLife > 0 && !player.Character.HardcoreDeathRecorded
                    && player.Layout.AreaTransitions.Any(t => t.Id == use.TargetId && ReferenceEquals(t.Transition, gate)))
                {
                    int action = player.ActionCount;
                    var target = global::Game.GateArrival(player.Layout, gate);
                    ScheduleDelveTravel(module, player, state, model, async () =>
                    {
                        if (player.ActionCount != action || !player.Layout.AreaTransitions.Any(t => t.Id == use.TargetId && ReferenceEquals(t.Transition, gate))) return;
                        await LocalDelveTeleport(module, player, target, model, action);
                    });
                }
                return true;
            }
            if (state.AzuriteController != 0 && use.TargetId == state.AzuriteController)
            {
                if (state.AzuriteState == 2 && state.Journey is { } journey
                    && await world.WalkUpTo(state.AzuriteControllerCell.X, state.AzuriteControllerCell.Y, ObjectReach, at)
                    && state.AzuriteState == 2 && Current(player) && player.PlayerLife > 0
                    && use.TargetId == state.AzuriteController && ReferenceEquals(state.Journey, journey))
                {
                    state.AzuriteState = 3;
                    await global::Game.SendWorldRecord(player, state.AzuriteController,
                        InstanceEntities.TransitionableUpdate(state.AzuriteController, 5, 3), "0x02bc Azurite1_Q controller state 3");
                    foreach (uint spawner in state.AzuriteSpawners)
                        await global::Game.SendWorldRecord(player, spawner, InstanceEntities.TransitionableUpdate(spawner, 3, 2),
                            "0x02bc AzuriteSpawnerEffect 1->2");
                    if (!ClientHasQuestFlag(player, DelveEncounterStartedFlag))
                        await SetQuestFlags(player, [DelveEncounterStartedFlag]);
                }
                return true;
            }
            if (state.HubViewer != 0 && use.TargetId == state.HubViewer)
            {
                // The hub viewer's Targetable requires DelveEncounterComplete. The mine's
                // intro uses a different object and must remain accessible before this flag.
                bool Available() => Current(player) && player.PlayerLife > 0 && state.HubViewer == use.TargetId
                    && player.Character.LeagueQuestFlags.Contains(Quests.League.DelveEncounterComplete);
                if (Available() && await world.WalkUpTo(state.HubViewerCell.X, state.HubViewerCell.Y, ObjectReach, at)
                    && Available()) await OpenChart(module, PlayerOf(player));
                return true;
            }
            if (ChartTarget(state, use.TargetId) is { } cell)
            {
                // The walk can outlive the node's scene or a Crawler replacement.
                var instance = player.Instance;
                if (await world.WalkUpTo(cell.X, cell.Y, ObjectReach, at)
                    && module.Lifetime.IsActive && Current(player) && player.PlayerLife > 0
                    && ReferenceEquals(player.Instance, instance)
                    && _states.TryGetValue(PlayerOf(player), out var current) && ReferenceEquals(current, state)
                    && ChartTarget(state, use.TargetId) == cell)
                    await OpenChart(module, PlayerOf(player));
                return true;
            }
            if (state.Vault is { } vault && use.TargetId == vault.Id)
            {
                if (!vault.Started.Task.IsCompleted && vault.Current()
                    && await world.WalkUpTo(vault.Cell.X, vault.Cell.Y, ObjectReach, at)
                    && ReferenceEquals(state.Vault, vault) && vault.Current())
                    vault.Started.TrySetResult(true);
                return true;
            }
            if (state.Generator != 0 && use.TargetId == state.Generator)
            {
                var generatorCell = state.GeneratorCell;
                var instance = player.Instance;
                bool SameGenerator() => module.Lifetime.IsActive && Current(player)
                    && ReferenceEquals(instance, player.Instance)
                    && _states.TryGetValue(PlayerOf(player), out var current) && ReferenceEquals(current, state)
                    && state.Generator == use.TargetId && state.GeneratorCell == generatorCell;
                if (await world.WalkUpTo(generatorCell.X, generatorCell.Y, ObjectReach, at) && SameGenerator())
                {
                    await ModuleWorld.OpenWindow(player, GeneratorWindowOwner,
                        InstanceWaypoints.OpenUi(InstanceDelve.UpgradesUi, 1), "Open Delve equipment upgrades",
                        anchor: generatorCell,
                        prepare: () => PlayerOf(player).Send(DelveData(PlayerOf(player)), "Voltaxic Generator resources"),
                        setOpen: open => state.GeneratorOpen = open, still: SameGenerator);
                }
                return true;
            }
            return false;
        });
        GameEvents.NpcOption.Add(module.Manifest.Id, async talk =>
        {
            // Text comes first, as for any NPC: these are the options with only a script.
            if (talk.HasText) return false;
            var world = WorldOf(talk.Player);
            // Niko's View Subterranean Chart: SendOpenScreen( DelveMapScreen, 1 ), S→C 0x7b kind 0x1c with 1.
            if (talk.Script.Contains("DelveMapScreen", StringComparison.Ordinal))
            {
                await world.NpcClose("0x0084 close NPC dialogue for Subterranean Chart");
                await OpenChart(module, talk.ModPlayer);
                return true;
            }
            // Niko's Visit Mine Encampment: BeginDelve(), to the Azurite Mine Encampment, as /goto does.
            if (talk.Script.Contains("BeginDelve", StringComparison.Ordinal))
            {
                await world.NpcClose("0x0084 close NPC dialogue for Mine Encampment");
                await VisitMineEncampment(module, talk.Player, $"{talk.Npc}: {talk.Option}");
                return true;
            }
            return false;
        });
        GameEvents.Packet(InstanceDelve.ReturnToWorldId).Add(module.Manifest.Id, async (player, _) =>
        {
            if (player.Closed || player.LeavingArea || player.PendingTransfer is not null || player.PlayerLife == 0) return true;
            if (player.Layout.Hash is not (InstanceDelve.MineArea or Hub)) return false;
            var (dest, instance) = ResolveReturnTarget(player);
            if (instance != 0 && await AreaInstances.Gone(player, dest, instance))
                instance = 0;
            if (player.Closed || player.LeavingArea || player.PendingTransfer is not null || player.PlayerLife == 0) return true;
            bool atWaypoint = WaypointCatalog.Areas.Find(dest) is not null || HideoutCatalog.ByArea(dest) is not null;
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0186 Delve return to world 0x{dest:x4}" +
                (instance != 0 ? $" instance {instance}" : ""));
            await ChangeArea(player,
                new PendingTransfer(dest, instance, false, AtWaypoint: atWaypoint, AtSpawn: !atWaypoint)
                    { TransitionType = InstanceTransfer.TransitionWaypoint }, "Delve return to world");
            return true;
        });
        GameEvents.Packet(InstanceDelve.RouteId).Add(module.Manifest.Id, (player, bytes) =>
        {
            if (InstanceDelve.RouteLength(bytes) != bytes.Length) return Task.FromResult(false);
            var route = InstanceDelve.ReadRoute(bytes);
            if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
                || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded
                || player.Layout.Hash is not (Hub or InstanceDelve.MineArea)) return Task.FromResult(true);
            var modPlayer = PlayerOf(player);
            var state = StateFor(modPlayer);
            ScheduleDelveTravel(module, player, state, "route request", () => RequestTrip(module, modPlayer, route));
            return Task.FromResult(true);
        });
        foreach (ushort id in new[] { InstanceDelve.UpgradesRequestId, InstanceDelve.UpgradeId, InstanceDelve.PurchaseId })
            GameEvents.Packet(id).Add(module.Manifest.Id, async (player, bytes) =>
            {
                await UseEquipment(module, PlayerOf(player), id, bytes);
                return true;
            });
        // C→S 0x23f: the Delve chart (opened by Niko) asks for its data; S→C 0x240 answers (an empty chart for now).
        GameEvents.Packet(InstanceDelve.ChartRequestId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (bytes.Length != 2) return false;
            var mine = Mine(module, PlayerOf(player));
            var probe = StateFor(PlayerOf(player)).ChartProbe;
            uint a = probe?.A ?? mine.Seed; ushort b = probe?.B ?? (ushort)Math.Clamp(mine.NikoDepth, 0, ushort.MaxValue);
            IReadOnlyList<InstanceDelve.Cell> cells = probe is { } value ? value.Cells : mine.Chart();
            await PlayerOf(player).Send(InstanceDelve.Chart(a, b, cells), $"0x0240 Delve chart: {a}, {b}, {cells.Count} cell(s) {string.Join(" ", cells)}");
            var world = WorldOf(PlayerOf(player));
            await PlayerOf(player).Send(DelveData(PlayerOf(player)), "Delve chart resource snapshot");
            await RefreshGauge(PlayerOf(player), world);
            return true;
        });
        GameEvents.Command(module.Manifest.Id, "delve_crawler", "/delve_crawler [x y degrees] (dev: create the Delve Crawler in the Azurite Mine Encampment, or move and turn the one there; a click on it opens the Subterranean Chart)", (player, args) => CrawlerCommand(module, PlayerOf(player), args));
        GameEvents.Command(module.Manifest.Id, "sulphite", "/sulphite <amount 0-65535> (dev: the league account's Voltaxic Sulphite, sent as Delve data 0x228)", async (player, args) =>
        {
            if (args.Length != 1 || !ushort.TryParse(args[0], out ushort amount)) throw new ArgumentException("/sulphite <amount 0-65535>");
            var world = WorldOf(PlayerOf(player));
            SulphiteAccount(player, world).Change(SulphiteKey, _ => amount.ToString());
            await PlayerOf(player).Send(DelveData(PlayerOf(player)), $"0x0228 Delve data: {amount} sulphite (/sulphite)");
            await RefreshGauge(PlayerOf(player), world);
            if (amount >= DelveMine.FirstDepthCost && !player.Character.HasQuestFlag(NikoEnoughSulphiteFlag))
                await SetQuestFlags(player, [NikoEnoughSulphiteFlag]);
            await PlayerOf(player).Tell($"Sulphite: {amount}");
        });
        GameEvents.Command(module.Manifest.Id, "delve_chart", "/delve_chart <u32> <u16> [<u16> <u16> <u64> <u8> <u32> ...] (dev: what the next Delve chart (S→C 0x240) carries, to work out its fields)", async (player, args) =>
        {
            try
            {
                var n = args.Select(a => a.StartsWith("0x") ? Convert.ToUInt64(a[2..], 16) : ulong.Parse(a)).ToArray();
                var cells = new List<InstanceDelve.Cell>();
                for (int i = 2; i + 4 < n.Length; i += 5) cells.Add(new((ushort)n[i], (ushort)n[i + 1], n[i + 2], (byte)n[i + 3], (uint)n[i + 4]));
                var state = StateFor(PlayerOf(player));
                state.ChartProbe = (n.Length > 0 ? (uint)n[0] : 0, n.Length > 1 ? (ushort)n[1] : (ushort)0, cells);
                await PlayerOf(player).Tell($"Next Delve chart: {state.ChartProbe.Value.A}, {state.ChartProbe.Value.B}, {cells.Count} cell(s). Open it from Niko.");
            }
            catch (FormatException) { await PlayerOf(player).Tell("Numbers only (decimal or 0x…)."); }
        });
    }

    async Task CrawlerCommand(IModuleContext module, IPlayer player, string[] args)
    {
        var world = WorldOf(player);
        if (world.AreaHash is not (Hub or InstanceDelve.MineArea)) { await player.Tell("Only in the Azurite Mine Encampment or mine"); return; }
        var state = StateFor(player);
        if (args.Length == 3 && int.TryParse(args[0], out int x) && int.TryParse(args[1], out int y) && float.TryParse(args[2],
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float degrees))
        {
            float radians = degrees * (MathF.PI / 180);
            var layout = PlayerOf(player).Layout;
            if (!float.IsFinite(radians) || x < 0 || y < 0 || x >= layout.GridW || y >= layout.GridH) return;
            if (state.Crawler == 0) await SpawnCrawler(module, player);
            uint crawler = state.Crawler;
            bool Valid() => crawler != 0 && state.Crawler == crawler && module.Lifetime.IsActive && Current(PlayerOf(player));
            if (!Valid()) return;
            state.CrawlerCell = (x, y);
            if (world.AreaHash == InstanceDelve.MineArea && state.Rail?.Points[^1] == (x, y) && Mine(module, player).Pending is null)
                PlayerOf(player).Instance.SetState(DestinationFlag(player));
            await global::Game.SendWorldRecord(player, crawler, InstanceProtocol.Teleport(crawler, x, y, 0x7fffffff, InstanceProtocol.FollowTerrainZ), $"Delve Crawler to ({x}, {y})");
            if (!Valid()) return;
            await global::Game.SendWorldRecord(player, crawler, InstanceHideoutEditing.Rotation(crawler, radians), $"Delve Crawler turned {degrees}°");
            uint[] parts;
            lock (state.Attachments)
            {
                if (!Valid()) return;
                parts = [.. state.Attachments];
            }
            foreach (uint part in parts)
            {
                if (!Valid()) return;
                await global::Game.SendWorldRecord(player, part, InstanceProtocol.Teleport(part, x, y, 0x7fffffff, InstanceProtocol.FollowTerrainZ));
            }
            if (!Valid()) return;
            await BlockCrawler(module, player, state, x, y, radians);
            if (!Valid()) return;
            await player.Tell($"Delve Crawler at ({x}, {y}), {degrees}°");
            return;
        }
        await SpawnCrawler(module, player);
        if (state.Crawler == 0 || !module.Lifetime.IsActive) return;
        await player.Tell($"Delve Crawler 0x{state.Crawler:x} at {state.CrawlerCell}");
    }

    async Task SpawnGenerator(IModuleContext module, IPlayer player)
    {
        var world = WorldOf(player);
        var state = StateFor(player);
        if (world.AreaHash is not (Hub or InstanceDelve.MineArea) || state.Generator != 0) return;
        var objects = ServerLevels.For(PlayerOf(player).Layout.Id, PlayerOf(player).Seed)?.RoomObjects;
        var bench = objects?.FirstOrDefault(o => o.Type == DelveGeneratorObject.MetadataPath);
        var cable = objects?.FirstOrDefault(o => o.Type == DelveGeneratorCablesObject.MetadataPath);
        var (x, y) = bench is { } b ? (b.X, b.Y) : GeneratorAt;
        var (cx, cy) = cable is { } c ? (c.X, c.Y) : (382, 370);
        state.GeneratorCell = (x, y);
        uint id = world.NewObjectId();
        if (!await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(DelveGeneratorObject.MetadataPath),
            new DelveGeneratorObject(x, y, bench?.Rotation ?? 5.12494f).Blob()), $"Voltaxic Generator 0x{id:x} at ({x}, {y})")) return;
        state.Generator = id;
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id));
        world.SetBlocker(id, x, y, ObjectReach);
        uint cables = world.NewObjectId();
        if (await global::Game.SendWorldCreate(player, cables, InstanceEntities.CreateObject(cables, InstanceEntities.ObjectTypeHash(DelveGeneratorCablesObject.MetadataPath),
            new DelveGeneratorCablesObject(cx, cy, cable?.Rotation ?? 5.15258f).Blob()), "Voltaxic Generator cables"))
            await global::Game.SendWorldRecord(player, cables, InstanceProtocol.EnterWakeZone(cables));
        await SyncExclamation(player, state);
    }

    async Task UseEquipment(IModuleContext module, IPlayer player, ushort id, byte[] bytes)
    {
        var world = WorldOf(player);
        if (!_states.TryGetValue(player, out var state) || !world.PlayerReady || world.AreaHash is not (Hub or InstanceDelve.MineArea) || !state.GeneratorOpen || state.Generator == 0) return;
        if (world.OpenWindowOwner != GeneratorWindowOwner || !PlayerWalk.InWalkUpRange(player.Position, state.GeneratorCell, ObjectReach))
        {
            state.GeneratorOpen = false;
            return;
        }
        bool changed = false;
        int upgradeType = -1;
        if (id == InstanceDelve.UpgradeId)
        {
            upgradeType = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2));
            changed = ChangeEquipment(world.AccountData, p => DelveEquipment.UpgradeEquipment(p, upgradeType));
        }
        else if (id == InstanceDelve.PurchaseId && bytes[2] <= 1)
            changed = ChangeEquipment(world.AccountData, p => DelveEquipment.Purchase(p, bytes[2] != 0, bytes[3]));
        await player.Send(DelveData(player), "Delve equipment state");
        if (id is InstanceDelve.UpgradeId or InstanceDelve.PurchaseId)
            await player.Send(InstanceDelve.PurchaseResult(changed), $"0x022b Delve generator result {(changed ? 1 : 0)}");
        if (changed)
        {
            var equipment = Equipment(world.AccountData);
            await player.Send(InstanceDelve.AzuriteChanged(equipment.Azurite), $"0x0227 Delve azurite: {equipment.Azurite}");
            await world.RefreshStats();
            if (id == InstanceDelve.UpgradeId)
            {
                state.LightStats = null;
                if (world.AreaHash == InstanceDelve.MineArea && state.CrawlerLight != 0)
                {
                    var p = PlayerOf(player);
                    var (crawlerRadius, flareRadius, _) = DelveLightStats(p, player, state);
                    AttachLightSourceAuras(p, state.CrawlerLight, (byte)Math.Clamp(crawlerRadius, 1, byte.MaxValue));
                    uint[] trails, flares;
                    lock (state.LightLock)
                    {
                        trails = [.. state.TrailLights.Keys];
                        flares = [.. state.FlareLights.Keys];
                    }
                    foreach (uint tid in trails) AttachLightSourceAuras(p, tid, (byte)Math.Clamp(crawlerRadius, 1, byte.MaxValue));
                    foreach (uint fid in flares) AttachLightSourceAuras(p, fid, (byte)Math.Clamp(flareRadius, 1, byte.MaxValue));
                }
                if (upgradeType == 0)
                    await RefreshGauge(player, world);
            }
            if (id == InstanceDelve.PurchaseId)
            {
                var p = PlayerOf(player);
                bool flare = bytes.Length > 2 && bytes[2] != 0;
                if (flare)
                    await global::Game.SendWorldRecord(p, p.Id, InstanceDelve.EquipmentCount(p.Id, equipment.Flares), $"0x022f Delve flare remaining: {equipment.Flares}");
                List<int> crafted = [];
                if (equipment.Dynamite >= 1)
                {
                    if (!p.Character.LeagueQuestFlags.Contains(Quests.League.DelveCraftedDynamite))
                        crafted.Add(Quests.League.DelveCraftedDynamite);
                    if (!p.Character.LeagueQuestFlags.Contains(Quests.League.DelveDynamiteUnlocked))
                        crafted.Add(Quests.League.DelveDynamiteUnlocked);
                }
                if (equipment.Flares >= 2 && !p.Character.LeagueQuestFlags.Contains(Quests.League.DelveCraftedFlares))
                    crafted.Add(Quests.League.DelveCraftedFlares);
                if (crafted.Count > 0)
                    await SetLeagueQuestFlags(p, crafted);
            }
            var p2 = PlayerOf(player);
            await SyncNikoAzuriteFlag(player);
            await SyncExclamation(PlayerOf(p2), state);
        }
    }

    // The Delve Crawler in the Azurite Mine Encampment. A click on it opens the Subterranean Chart, as Niko's option does.
    async Task SpawnCrawler(IModuleContext module, IPlayer player)
    {
        var world = WorldOf(player);
        var state = StateFor(player);
        if (world.AreaHash is not (Hub or InstanceDelve.MineArea) || state.Crawler != 0 || state.RailUnavailable) return;
        var owner = PlayerOf(player);
        if (!module.Lifetime.IsActive || owner.Instance.ContentState.ContainsKey(SceneKey(owner) + ":swap")) return;
        var rails = world.AreaHash == InstanceDelve.MineArea ? DelveRailRoute.Load(player.AreaId, PlayerOf(player).Seed) : null;
        state.Rail = rails;
        if (world.AreaHash == InstanceDelve.MineArea && rails is null) { state.RailUnavailable = true; return; }
        bool mine = world.AreaHash == InstanceDelve.MineArea;
        bool savedDestination = mine && PlayerOf(player).Instance.HasState(DestinationFlag(player));
        DelveMine? currentMine = mine ? Mine(module, player) : null;
        byte[]? loadedTerrain = mine ? ServerLevels.DelveTerrain(owner.Seed) : null;
        var pending = currentMine is not null && TryActivePending(currentMine, owner, out var active)
            && loadedTerrain is not null
            && DelveTerrain.ContainsConnectedRoute(loadedTerrain, active.Route) ? active : null;
        if (mine && !savedDestination && pending is null && currentMine is not null
            && loadedTerrain is not null
            && DelveTerrain.CellOrigin(loadedTerrain, currentMine.Current) is { } currentOrigin)
        {
            var end = rails!.Points[^1];
            if (end.X >= currentOrigin.X && end.X < currentOrigin.X + 575
                && end.Y >= currentOrigin.Y && end.Y < currentOrigin.Y + 575)
                savedDestination = true;
        }
        var (x, y) = world.AreaHash == Hub ? CrawlerAt : rails!.Points[savedDestination ? ^1 : 0];
        await ResetPresentation(player, state);
        DelveJourney? preview = mine ? new DelveJourney(rails!.Points, 0, validateTrigger: at => ValidateTriggerCell(owner.Layout, at)) : null;
        float rotation = preview is not null ? preview.Heading(savedDestination ? preview.Length : 0) : CrawlerRotation;
        await CreateCrawlerBody(module, player, state, x, y, rotation, robot: mine);
        if (state.Crawler == 0 || !module.Lifetime.IsActive) return;
        if (!mine) await BlockCrawler(module, player, state, x, y, rotation);
        if (mine && savedDestination) await EnsureDestinationLight(player, state, (x, y));
        // Mine nodes replace the old DelveMapViewer checkpoint pads: DelveNodeNoEncounter at the entrance,
        // DelveNode (with its StateMachine) at the destination; SpawnMineNodes creates them once.
        // Recreate the waiting trigger only while a route is pending (after Niko's first mine encounter).
        if (mine && pending is not null && !savedDestination && preview is not null)
            await ShowStartBoundary(player, state, preview.TriggerAt, () => module.Lifetime.IsActive && state.Journey is null);
    }

    static Task RemoveSceneObject(IPlayer modPlayer, uint id) => RemoveSceneObject(modPlayer, id, null);

    static async Task RemoveSceneObject(IPlayer modPlayer, uint id, byte? minimapIconComponent)
    {
        var player = PlayerOf(modPlayer);
        if (minimapIconComponent is byte mi)
            await global::Game.SendWorldRecord(modPlayer, id, InstanceEntities.HideMinimapIcon(id, mi));
        await global::Game.SendWorldRemoval(player, id);
    }

    static (int X, int Y)? ChartTarget(State state, uint id)
    {
        if (state.MineNodes.TryGetValue(id, out var node)) return (node.X, node.Y);
        return id != 0 && id == state.Crawler ? state.CrawlerCell : null;
    }

    async Task OpenChart(IModuleContext module, IPlayer player)
    {
        var raw = PlayerOf(player);
        var current = GameEvents.NpcOptionGuard(raw);
        if (current is not null && !current()) return;
        if (_states.TryGetValue(player, out var st)) st.GeneratorOpen = false;
        if (player.AreaId is HubId or MineId) PrepareNikoTunnel(player);
        await PublishChart(module, player);
        await Send(raw, InstanceWaypoints.OpenUi(InstanceNpcs.DelveMapUi, 1), "Open Delve chart at saved checkpoint",
            still: current);
    }

    async Task PublishChart(IModuleContext module, IPlayer player)
    {
        var mine = Mine(module, player);
        ushort mineshaft = (ushort)Math.Clamp(mine.NikoDepth, 0, ushort.MaxValue);
        await player.Send(InstanceDelve.Chart(mine.Seed, mineshaft, mine.Chart()), $"Delve chart saved checkpoint ({mine.Current.X}, {mine.Current.Y})");
        await player.Send(DelveData(player), "Delve chart resource snapshot");
    }

    async Task PublishIncrementalChart(IModuleContext module, IPlayer player, IReadOnlyList<DelveMine.Point> route)
    {
        var mine = Mine(module, player);
        ushort mineshaft = (ushort)Math.Clamp(mine.NikoDepth, 0, ushort.MaxValue);
        var cells = mine.DeltaChart(route);
        await player.Send(InstanceDelve.Chart(mine.Seed, mineshaft, cells),
            $"0x0240 Delve incremental chart ({cells.Count} block(s))");
    }

    async Task HandleDelveEquipmentThrow(IModuleContext module, Player player, bool isFlare, (int X, int Y) target)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (InDelveHubSubArea(player)) return;
        var modPlayer = PlayerOf(player);
        var world = WorldOf(modPlayer);
        byte remaining = 0;
        bool spent = ChangeEquipment(world.AccountData, p =>
        {
            if (isFlare)
            {
                if (p.Flares == 0) return null;
                remaining = (byte)(p.Flares - 1);
                return p with { Flares = remaining };
            }
            if (p.Dynamite == 0) return null;
            remaining = (byte)(p.Dynamite - 1);
            return p with { Dynamite = remaining };
        });
        if (!spent) return;

        var spot = isFlare ? player.Walk.Position(AreaTime(player)) : player.Layout.Near(target);
        if (isFlare)
            await global::Game.SendWorldRecord(player, player.Id, InstanceDelve.EquipmentCount(player.Id, remaining),
                $"0x022f Delve flare remaining: {remaining}");
        await modPlayer.Send(DelveData(modPlayer, flag: 2), $"0x0228 Delve mid-instance resync (flag=2, {(isFlare ? "flares" : "dynamite")}={remaining})");

        var state = StateFor(modPlayer);
        var stats = DelveEquipment.Stats(Equipment(world.AccountData)).GroupBy(s => s.Key)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
        int epoch = player.ProjectileEpoch;
        bool valid() => module.Lifetime.IsActive && !player.Closed && !player.LeavingArea && player.ProjectileEpoch == epoch;

        if (isFlare)
        {
            uint flareId = player.TakeObjectId();
            lock (state.ActiveFlares) state.ActiveFlares.Add(flareId);
            await global::Game.SendWorldCreate(player, flareId, InstanceEntities.CreateObject(flareId,
                InstanceEntities.ObjectTypeHash(DelveTrailLightObject.MetadataPath),
                new DelveTrailLightObject(spot.X, spot.Y).Blob()), $"Delve flare 0x{flareId:x} at {spot}", valid);
            await global::Game.SendWorldRecord(player, flareId, InstanceProtocol.EnterWakeZone(flareId), null, valid);
            RegisterFlareLight(player, state, flareId, spot);
            int incPct = stats.GetValueOrDefault(Stat.DelveFlareDurationPlusPct);
            double baseSec = 10.0 + stats.GetValueOrDefault(Stat.DelveFlareDurationMsPlus) / 1000.0;
            double durationSec = Math.Clamp(baseSec * (100 + incPct) / 100.0, 4.0, 35.0);
            if (Quantities.HasOverrides)
                durationSec = Math.Clamp(Quantities.OfDouble("delve_flare_duration_sec", durationSec,
                    DelveFlareDurationInputs, [baseSec, incPct], LeagueFor(player)), 4.0, 35.0);
            _ = ExpireFlareAsync(player, modPlayer, state, flareId, durationSec, valid);
        }
        else
        {
            uint dynId = player.TakeObjectId();
            var pos = player.Walk.Position(AreaTime(player));
            float rot = MathF.Atan2(spot.Y - pos.Y, spot.X - pos.X);
            await global::Game.SendWorldCreate(player, dynId, InstanceEntities.CreateObject(dynId,
                InstanceEntities.ObjectTypeHash(DelveDynamiteObject.MetadataPath),
                new DelveDynamiteObject(spot.X, spot.Y, rot).Blob()), $"Delve dynamite 0x{dynId:x} at {spot}", valid);
            int radius = (int)Math.Clamp(25.0 * (100 + stats.GetValueOrDefault(Stat.DelveDynamiteRadiusPlusPct)) / 100.0, 15.0, 60.0);
            int dynDmgInc = stats.GetValueOrDefault(Stat.DelveDynamiteDamagePlusPct);
            int dmgPct = Math.Max(100, 100 + dynDmgInc);
            if (Quantities.HasOverrides)
                dmgPct = (int)Math.Clamp(Quantities.Of("delve_dynamite_damage_pct", dmgPct,
                    DelveDynamiteDamageInputs, [dynDmgInc], LeagueFor(player)), 100, int.MaxValue);
            _ = DetonateDynamiteAsync(player, modPlayer, dynId, spot, radius, dmgPct, valid);
        }
    }

    static async Task ExpireFlareAsync(Player player, IPlayer modPlayer, State state, uint flareId, double seconds, Func<bool> valid)
    {
        try
        {
            await AreaDelay(player, seconds);
            lock (state.ActiveFlares) state.ActiveFlares.Remove(flareId);
            UnregisterFlareLight(player, state, flareId);
            if (valid()) await RemoveSceneObject(modPlayer, flareId);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    static async Task DetonateDynamiteAsync(Player player, IPlayer modPlayer, uint dynId, (int X, int Y) spot,
        int radius, int dmgPct, Func<bool> valid)
    {
        try
        {
            await AreaDelay(player, 0.75);
            if (!valid()) return;
            await RemoveSceneObject(modPlayer, dynId);
            if (player.Area is null) return;
            await BreakWalls(player, spot, radius);
            KeyValuePair<uint, SpawnedMonster>[] targets;
            using (global::Game.ProjectileMutation(player, advance: false, phase: "delve dynamite"))
                targets = [.. player.Area.MonstersNear(spot, radius)];
            foreach (var (id, m) in targets)
            {
                if (!m.Hostile || m.Dead || m.Life <= 0) continue;
                // DelveDynamite columns 4..7, in MonsterRarity order.
                var pcts = _dynamiteRarityPcts;
                int percent = m.Rarity switch
                {
                    MonsterRarity.Normal => pcts[0],
                    MonsterRarity.Magic => pcts[1],
                    MonsterRarity.Rare => pcts[2],
                    _ => pcts[3]
                };
                int baseDamage = (int)Math.Clamp(Math.Round(m.MaxLife * (percent / 100d) * (dmgPct / 100d)), 1, int.MaxValue);
                await global::Game.HitMonster(player, id, m, baseDamage, "Delve Dynamite", log: false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    static Task CreateCrawlerBody(IModuleContext module, IPlayer player, State state, int x, int y, float rotation, bool robot) =>
        global::Game.Private(PlayerOf(player), () => SendCrawlerBody(module, player, state, x, y, rotation, robot));

    static async Task SendCrawlerBody(IModuleContext module, IPlayer player, State state, int x, int y, float rotation, bool robot)
    {
        var world = WorldOf(player);
        var crawlerPlayer = PlayerOf(player);
        var instance = crawlerPlayer.Instance;
        bool Here() => !crawlerPlayer.Closed && !crawlerPlayer.LeavingArea && ReferenceEquals(instance, crawlerPlayer.Instance);
        // Stopping does not drain asynchronous hooks. The next generation retries on its area tick
        // once the retiring generation has finished removing its private objects.
        string key = SceneKey(crawlerPlayer) + ":swap";
        if (!instance.ContentState.TryAdd(key, "")) return;
        try
        {
            uint previous;
            lock (state.Attachments)
            {
                if (!module.Lifetime.IsActive || !Here()) return;
                previous = state.Crawler;
                state.Crawler = 0;
            }
            ClearLightSourceAuras(crawlerPlayer, state.CrawlerLight);
            state.CrawlerLight = 0;
            if (previous != 0)
                await RemoveSceneObject(player, previous, state.CrawlerMinimapIndex ?? 4);
            await RemoveAttachments();
            if (!module.Lifetime.IsActive || !Here()) return;
            // Allocate fresh entity ids whenever the Crawler body swaps forms: 0x02bd defers awake object removal to tick
            // end in the 3.29 client (FUN_14218ddf0), so reusing the removed id in the same tick logs "Replacing awake object".
            uint id = world.NewObjectId();
            bool created = await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(robot ? DelveRobotObject.MetadataPath : DelveMapViewerObject.MetadataPath),
                robot ? (new DelveRobotObject(x, y, rotation) { LightRadius = state.CrawlerLightRadius }).Blob() : new DelveMapViewerObject(x, y, rotation).Blob()),
                $"0x02bb create the Delve Crawler 0x{id:x} at ({x}, {y})");
            if (!created) return;
            byte minimap = robot ? (byte)8 : (byte)4;
            try
            {
                if (!module.Lifetime.IsActive || !Here()) return;
                await WakeCrawler(player, state, x, y, id, robot);
                lock (state.Attachments)
                {
                    if (!module.Lifetime.IsActive || !Here()) return;
                    state.CrawlerCell = (x, y);
                    state.CrawlerMinimapIndex = minimap;
                    state.Crawler = id;
                }
            }
            finally
            {
                if (state.Crawler != id && Here())
                {
                    ClearLightSourceAuras(crawlerPlayer, state.CrawlerLight);
                    state.CrawlerLight = 0;
                    await RemoveSceneObject(player, id, minimap);
                    await RemoveAttachments();
                }
            }
        }
        finally { instance.ContentState.TryRemove(key, out _); }

        // The swap owns creation until cleanup finishes. Never hold the list lock across a send.
        async Task RemoveAttachments()
        {
            uint[] parts;
            lock (state.Attachments) parts = [.. state.Attachments];
            foreach (uint part in parts)
                await RemoveSceneObject(player, part);
            lock (state.Attachments) state.Attachments.Clear();
        }
    }

    static async Task WakeCrawler(IPlayer player, State state, int x, int y, uint id, bool robot)
    {
        var world = WorldOf(player);
        var crawlerPlayer = PlayerOf(player);
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), $"0x01a9 Delve Crawler 0x{id:x} enters wake zone");
        // DelveMapViewer's own transition callbacks select clips for its waypoint model, not this two-clip rig.
        // Explicitly select idle_01 (rig index 0), which loops the running engine's shake and sound.
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, 0, 1), "Crawler idle_01");
        foreach (var (model, bone, light) in new[] {
            (DelveCrawlerAttachmentObject.LeftWheel, "aux_L_wheel_attachment", false),
            (DelveCrawlerAttachmentObject.RightWheel, "aux_R_wheel_attachment", false),
            (DelveCrawlerAttachmentObject.Torch, "aux_main_tip", true) })
        {
            // The real robot's Wheels component creates and rotates its own meshes from actual displacement.
            if (robot && !light) continue;
            uint part = world.NewObjectId();
            string type = light ? DelveCrawlerAttachmentObject.LightType : EffectObject.TypePath;
            if (!await global::Game.SendWorldCreate(player, part, InstanceEntities.CreateObject(part, InstanceEntities.ObjectTypeHash(type),
                new DelveCrawlerAttachmentObject(x, y, id, model, bone, light).Blob()), $"Crawler attachment 0x{part:x}: {bone}")) continue;
            lock (state.Attachments) state.Attachments.Add(part);
            await global::Game.SendWorldRecord(player, part, InstanceProtocol.EnterWakeZone(part));
            // The parked DelveMapViewer has no Buffs component. Its powered DelveLight torch
            // and the roaming DelveRobot both have one, so only those can host the aura records.
            if (light && crawlerPlayer.Layout.Id == MineId)
            {
                state.CrawlerLight = robot ? id : part;
                var (crawlerRadius, _, _) = DelveLightStats(crawlerPlayer, player, state);
                AttachLightSourceAuras(crawlerPlayer, state.CrawlerLight, (byte)Math.Clamp(crawlerRadius, 1, byte.MaxValue));
            }
        }
    }

    // The Crawler's type does not block (DelveRobot.ot: no blocking), so the player walked through it: three invisible
    // blockers (Metadata/NPC/Blocker) along its facing, and the same squares for the server's walk.
    static async Task BlockCrawler(IModuleContext module, IPlayer player, State state, int x, int y, float rotation)
    {
        var world = WorldOf(player);
        foreach (uint old in state.Blockers)
        {
            world.RemoveBlocker(old);
            await global::Game.SendWorldRemoval(player, old, $"0x02bd remove the Crawler blocker 0x{old:x}");
        }
        state.Blockers.Clear();
        foreach (int along in new[] { -CrawlerHalfLength, 0, CrawlerHalfLength })
        {
            int bx = x + (int)MathF.Round(along * MathF.Sin(rotation)), by = y - (int)MathF.Round(along * MathF.Cos(rotation));
            uint id = world.NewObjectId();
            state.Blockers.Add(id);
            world.SetBlocker(id, bx, by, ObjectReach);
            await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WalkBlockerObject.MetadataPath),
                new WalkBlockerObject(bx, by).Blob()), $"0x02bb create the Crawler blocker 0x{id:x} at ({bx}, {by})");
            await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id));
        }
        await world.PushOutOfCollision();
    }

    static bool HandleDelveAreaTransitions(AreaTransitionCatalog.LayoutTransitionContext context)
    {
        if (context.AreaId != MineId) return false;
        const string hubModelSuffix = "foothills_DelveEntrance01_area_transition.ao";
        const string mineModelSuffix = "delvemine_areatransition_v01_01_area_transition.ao";
        const string mineModel = "Metadata/Terrain/Mountain/Mines/Features/Delve/delvemine_areatransition_v01_01_area_transition.ao";
        var hubGate = context.Exits.FirstOrDefault(e => e.Object.Model?.EndsWith(hubModelSuffix, StringComparison.OrdinalIgnoreCase) == true);
        var mineGate = context.Exits.FirstOrDefault(e => e.Object.Model?.EndsWith(mineModelSuffix, StringComparison.OrdinalIgnoreCase) == true);
        if (hubGate is null && mineGate is null) return false;
        (int X, int Y)? fallback = null;
        byte startBiome = byte.MaxValue;
        if (hubGate is not null && mineGate is null)
            fallback = DelveMineStartFallback(context.Level, context.Seed, out startBiome);
        foreach (var e in context.Exits)
        {
            var o = e.Object;
            if (o.Model is not { } model) continue;
            bool isHub = model.EndsWith(hubModelSuffix, StringComparison.OrdinalIgnoreCase);
            bool isMine = model.EndsWith(mineModelSuffix, StringComparison.OrdinalIgnoreCase);
            if (!isHub && !isMine) continue;
            string what = $"{model.Split('/')[^1]} at ({o.X}, {o.Y})";
            float? height = float.IsNaN(o.Z) ? null : o.Z;
            var counterpart = isHub ? mineGate : hubGate;
            var pair = counterpart is not null ? (counterpart.Object.X, counterpart.Object.Y)
                : isHub && fallback is { } fb ? fb : ((int X, int Y)?)null;
            if (pair is not { } target)
            {
                context.Notes.Add($"{what}: paired Delve gate has no counterpart, not created");
                context.HandledExits.Add(e);
                continue;
            }
            var pairType = context.ResolveType(o.Type, what, out var pairSm);
            context.Placed.Add(new AreaTransitionObject(o.X, o.Y, context.AreaHash, o.Model, Rotation: o.Rotation, Height: height,
                Type: pairType)
            {
                Flipped = o.Mirrored, Scale = o.Scale,
                TeleportTo = target, Kind = 1, SourceType = o.Type,
                LayoutDisabled = !e.Enabled, StateMachine = pairSm,
            });
            context.HandledExits.Add(e);
            context.Notes.Add(counterpart is null
                ? $"{what}: Delve local teleport to current mine start at ({target.X}, {target.Y})"
                : $"{what}: Delve local teleport to paired gate at ({target.X}, {target.Y})");
        }
        if (hubGate is not null && mineGate is null && fallback is { } mine
            && context.Placed.FirstOrDefault(t => t.Model?.EndsWith(hubModelSuffix, StringComparison.OrdinalIgnoreCase) == true) is { } placedHub)
        {
            // The mine-side transition tile (delvemine_areatransition_v01_01.tdt) belongs only to the Mine tileset
            // (biome 0); other biomes' tilesets do not register its virtual .ao, so the client rejects the object
            // with Resource::Exception. The hub entrance .ao is loaded in every Delve_Main instead.
            string syntheticModel = startBiome == 0 ? mineModel : placedHub.Model!;
            context.Placed.Add(new AreaTransitionObject(mine.X, mine.Y, context.AreaHash, syntheticModel,
                Type: AreaTransitionObject.MetadataPath)
            {
                TeleportTo = (placedHub.GridX, placedHub.GridY), Kind = 1,
                SourceType = AreaTransitionObject.MetadataPath,
            });
            context.Notes.Add($"{syntheticModel.Split('/')[^1]} at ({mine.X}, {mine.Y}): "
                + $"synthetic mine-side pair to hub gate at ({placedHub.GridX}, {placedHub.GridY})");
        }
        return false;
    }

    /// <summary>Route-generated Delve_Main windows have no feature-1 MineEntrance room, so their first cell has no
    /// <c>delvemine_areatransition</c> object. Find the start room's DelveNode in the start terrain cell and return a
    /// nearby floor cell for a synthetic mine-side gate paired with the hub's <c>foothills_DelveEntrance01</c>.</summary>
    static (int X, int Y)? DelveMineStartFallback(ServerLevels.Level level, uint seed, out byte startBiome)
    {
        startBiome = byte.MaxValue;
        (int X, int Y)? node = null;
        (int X, int Y)? cell = null;
        if (ServerLevels.DelveTerrain(seed) is { } terrain
            && DelveTerrain.Anchor(terrain, destination: false, out startBiome) is { } anchor)
        {
            cell = anchor;
            node = level.RoomObjects
                .Where(o => o.Type.Contains("DelveNode", StringComparison.Ordinal))
                .Where(o => o.X >= cell.Value.X && o.X < cell.Value.X + 575
                    && o.Y >= cell.Value.Y && o.Y < cell.Value.Y + 575)
                .Select(o => ((int X, int Y)?)(o.X, o.Y)).FirstOrDefault();
        }
        if (node is null)
            // The ??= below picks the first DelveNode anywhere, not one in the Anchor
            // cell: startBiome then describes a cell the gate does not stand next to,
            // so the caller must place the hub model, not the biome-0 mine tileset.
            startBiome = byte.MaxValue;
        node ??= level.RoomObjects.Where(o => o.Type.Contains("DelveNode", StringComparison.Ordinal))
            .Select(o => ((int X, int Y)?)(o.X, o.Y)).FirstOrDefault();
        if (node is not { } n) return null;
        int preferredY = n.Y + 30;
        (int X, int Y) point = (n.X, preferredY);
        bool found = WalkableCell(level, point.X, point.Y);
        for (int r = 1; r <= 40 && !found; r++)
            for (int dy = -r; dy <= r && !found; dy++)
                foreach (int dx in new[] { -r, r })
                {
                    if (WalkableCell(level, n.X + dx, preferredY + dy))
                    {
                        point = (n.X + dx, preferredY + dy); found = true; break;
                    }
                    if (WalkableCell(level, n.X + dy, preferredY + dx))
                    {
                        point = (n.X + dy, preferredY + dx); found = true; break;
                    }
                }
        // No walkable cell within 40 of the point 30 below the node: fall back to the node,
        // and judge the hub-model test on the point returned.
        if (!found) point = (n.X, n.Y);
        // The chosen point may leave the start cell whose biome picked the model: the caller
        // then takes byte.MaxValue as "use the hub entrance model", not the biome-0 mine tileset.
        if (cell is { } c && (point.X < c.X || point.X >= c.X + 575 || point.Y < c.Y || point.Y >= c.Y + 575))
            startBiome = byte.MaxValue;
        return point;
    }

    static bool WalkableCell(ServerLevels.Level level, int x, int y) =>
        x >= 0 && y >= 0 && x < level.Width && y < level.Height && level.WalkAt(x, y) >= 2;
}

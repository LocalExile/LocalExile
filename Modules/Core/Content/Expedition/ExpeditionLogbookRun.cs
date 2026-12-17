using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Expedition Logbook activation from Dannig's Expedition Map UI (<c>C->S 0x00d9</c>, inv row 41
/// <c>ExpeditionMapMission</c>), 6-portal opening around Dannig with <c>PortalVariation = 169</c>
/// (<c>S->C 0x008f</c>), <c>ExpeditionPlugin</c> (<c>0x086a</c>) Logbook state
/// <c>[(byte)((faction &lt;&lt; 2) | 0x02), 0x00]</c>, <c>Ruleset 116</c> (<c>ExpeditionRules</c>),
/// area stat composition (area implicits including <c>Stat 14744</c>/<c>14803</c> + explicit Logbook mods),
/// and Dannig's Logbook-insertion voice lines (<c>NPCTextAudio 11906..11926</c>).
/// </summary>
public static class ExpeditionLogbookRun
{
    /// <summary><c>MicrotransactionPortalVariations[168].Index = 169</c> (<c>ExpeditionPortal.ao</c>).</summary>
    public const ushort LogbookPortalVariation = 169;

    /// <summary>Shared <see cref="MapDevice.Run.ContentData"/> keys shared with <c>AtlasAnomalies</c> (<c>RandomContentLogbook</c>).</summary>
    public const string ContentKeyLogbook = "expedition.logbook";
    public const string ContentKeyFaction = "expedition.faction";
    public const string ContentKeyAreaRow = "expedition.areaRow";
    public const string ContentKeyAreaHash = "expedition.areaHash";
    public const string ContentKeyAnomalyId = "atlas.anomalyId";
    public const string RandomContentLogbookAnomalyId = "RandomContentLogbook";

    const string DannigHideoutNpcId = "Metadata/NPC/League/Expedition/SagaHideout";
    const string DannigTownNpcId = "Metadata/NPC/League/Expedition/Saga";

    /// <summary>Resolved row from <c>ExpeditionAreas</c> joined with <c>WorldAreas</c>.</summary>
    public sealed record AreaEntry(
        int ExpeditionAreaRow,
        int WorldAreaRow,
        ushort Hash16,
        string Id,
        string Name,
        bool IsVaal,
        ushort TextAudioRow);

    /// <summary>Voice-line rows from <c>ExpeditionFactions</c> (<c>NPCTextAudio 11906..11926</c>).</summary>
    public sealed record FactionAudio(ushort Progress1, ushort Progress2Vaal, ushort Progress3Final);

    static Dictionary<ushort, AreaEntry> AreasByHash = [];
    static Dictionary<string, AreaEntry> AreasById = new(StringComparer.Ordinal);
    static FactionAudio?[] FactionAudios = new FactionAudio?[4];
    static ushort DannigNpcRow = 519; // NPCs[519] SagaHideout (fallback 511 Saga)
    static volatile bool DataLoaded;

    /// <summary>Loads <c>ExpeditionAreas</c>, <c>ExpeditionFactions</c>, and Dannig's <c>NPCs</c> row from <c>client.db</c>.</summary>
    public static void LoadData()
    {
        var areas = ClientTables.TableOrEmpty("WorldAreas").ToArray();
        var byHash = new Dictionary<ushort, AreaEntry>();
        var byId = new Dictionary<string, AreaEntry>(StringComparer.Ordinal);
        foreach (var row in ClientTables.TableOrEmpty("ExpeditionAreas"))
        {
            if (row.Index <= 0 || row.IntOrNull("Area") is not int waRow || waRow <= 0 || waRow >= areas.Length) continue;
            var wa = areas[waRow];
            if (wa.IntOrNull("HASH16") is not int h || h <= 0 || wa.TextOrNull("Id") is not { Length: > 0 } id) continue;
            var entry = new AreaEntry(
                ExpeditionAreaRow: row.Index,
                WorldAreaRow: waRow,
                Hash16: (ushort)h,
                Id: id,
                Name: wa.TextOrNull("Name") ?? id,
                IsVaal: (row.IntOrNull("__col5") ?? 0) != 0,
                TextAudioRow: (ushort)Math.Clamp(row.IntOrNull("TextAudio") ?? 0, 0, ushort.MaxValue));
            byHash[entry.Hash16] = entry;
            byId[entry.Id] = entry;
        }

        var audios = new FactionAudio?[4];
        foreach (var row in ClientTables.TableOrEmpty("ExpeditionFactions"))
        {
            if ((uint)row.Index >= audios.Length) continue;
            audios[row.Index] = new FactionAudio(
                Progress1: (ushort)Math.Clamp(row.IntOrNull("Progress1") ?? 0, 0, ushort.MaxValue),
                Progress2Vaal: (ushort)Math.Clamp(row.IntOrNull("Progress2Vaal") ?? 0, 0, ushort.MaxValue),
                Progress3Final: (ushort)Math.Clamp(row.IntOrNull("Progress3Final") ?? 0, 0, ushort.MaxValue));
        }

        ushort dannigRow = 0;
        foreach (var row in ClientTables.TableOrEmpty("NPCs"))
        {
            string? id = row.TextOrNull("Id");
            if (id == DannigHideoutNpcId) { dannigRow = (ushort)row.Index; break; }
            if (id == DannigTownNpcId && dannigRow == 0) dannigRow = (ushort)row.Index;
        }
        if (dannigRow != 0) DannigNpcRow = dannigRow;

        AreasByHash = byHash;
        AreasById = byId;
        FactionAudios = audios;
        DataLoaded = true;
    }

    /// <summary>Registers all Logbook activation, portal restoration, terrain plugin, ruleset, voice-line, and resurrect hooks.</summary>
    public static void Register(IModuleContext module)
    {
        if (!DataLoaded) LoadData();
        string id = module.Manifest.Id;
        GameEvents.Packet(InstanceExpedition.ActivateLogbookId).Add(id, HandleActivateLogbookAsync);
        InstanceEvents.TerrainPluginStates.Add(id, PlanTerrain);
        GameEvents.AreaRuleset.Add(id, HeaderRuleset);
        // Re-anchor Hideout Logbook portals on ClientReady (after QuestObjects, HideoutReady, and PortalsModule).
        GameEvents.ClientReady.Add(id, OnClientReadyAsync);
        GameEvents.InventoryChanged.Add(id, OnInventoryChangedAsync);
        GameEvents.ResurrectDestination.Add(id, ResolveResurrectDestination);
    }

    /// <summary>True when <paramref name="areaId"/> is one of the 15 Expedition Logbook world areas (<c>WA 1810..1824</c>).</summary>
    public static bool IsLogbookAreaId(string areaId)
    {
        if (!DataLoaded) LoadData();
        return AreasById.ContainsKey(areaId);
    }

    /// <summary>True when <paramref name="areaHash"/> is one of the 15 Expedition Logbook world areas (<c>WA 1810..1824</c>).</summary>
    public static bool IsLogbookAreaHash(ushort areaHash)
    {
        if (!DataLoaded) LoadData();
        return AreasByHash.ContainsKey(areaHash);
    }

    /// <summary>Resolves a Logbook <c>WorldAreas</c> entry by its <c>HASH16</c>.</summary>
    public static AreaEntry? ResolveArea(ushort areaHash)
    {
        if (!DataLoaded) LoadData();
        return AreasByHash.GetValueOrDefault(areaHash);
    }

    /// <summary>Resolves a Logbook <c>WorldAreas</c> entry by its <c>WorldAreas.Id</c>.</summary>
    public static AreaEntry? ResolveArea(string areaId)
    {
        if (!DataLoaded) LoadData();
        return AreasById.GetValueOrDefault(areaId);
    }

    /// <summary>Builds the 2-byte <c>ExpeditionPlugin</c> (<c>0x086a</c>) Logbook state: bits 2..7 = faction (0..3), bit 1 = 1.</summary>
    public static byte[] LogbookPluginState(int faction) =>
        [(byte)((Math.Clamp(faction, 0, ExpeditionTables.FactionIds.Length - 1) << 2) | 0x02), 0x00];

    /// <summary>True when <paramref name="player"/> is inside an active Logbook instance (Dannig Logbook or <c>RandomContentLogbook</c>).</summary>
    public static bool IsLogbookInstance(Player player)
    {
        if (IsLogbookAreaId(player.Layout.Id)) return true;
        if (MapRunOf(player)?.ContentData is { } cd && cd.TryGetValue(ContentKeyLogbook, out string? v) && v == "1") return true;
        if (ExpeditionTables.PluginId is { } plugin
            && ServerLevels.PluginStatesOf(player.Layout.Id, player.Seed) is { } states
            && states.TryGetValue(plugin, out var bytes)
            && bytes.Length >= 1 && (bytes[0] & 0x02) != 0)
            return true;
        return false;
    }

    /// <summary>Returns the Logbook's faction index (0..3) from terrain plugin state or <c>MapDevice.Run.ContentData</c>, or -1.</summary>
    public static int FactionOf(Player player)
    {
        if (ExpeditionTables.PluginId is { } plugin
            && ServerLevels.PluginStatesOf(player.Layout.Id, player.Seed) is { } states
            && states.TryGetValue(plugin, out var bytes))
        {
            int f = ExpeditionTables.FactionOf(bytes);
            if (f >= 0) return f;
        }
        if (MapRunOf(player)?.ContentData is { } cd && cd.TryGetValue(ContentKeyFaction, out string? raw)
            && int.TryParse(raw, out int parsed) && parsed is >= 0 and < 4)
            return parsed;
        return -1;
    }

    /// <summary>Area level of the current Logbook instance (clamped 1..100).</summary>
    public static byte LogbookAreaLevel(Player player) =>
        (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } run ? run.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);

    // ---- Terrain Plugin & Ruleset --------------------------------------------------------------------------------------

    /// <summary><see cref="InstanceEvents.TerrainPluginStates"/>: attaches <c>ExpeditionPlugin</c> (<c>0x086a</c>)
    /// Logbook state <c>[(byte)((faction &lt;&lt; 2) | 0x02), 0x00]</c> for Logbook runs without colliding with regular
    /// map encounters or <c>AtlasAnomalies</c>' <c>RandomContentLogbook</c>.</summary>
    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request)
    {
        if (!DataLoaded) LoadData();
        if (ExpeditionTables.PluginId is not { } pluginId) return null;

        // RandomContentLogbook emits its own ExpeditionPlugin state inside AtlasAnomalies so it works independently too.
        if (request.Map?.ContentData is { } cd)
        {
            if (cd.TryGetValue(ContentKeyAnomalyId, out string? anomalyId)
                && string.Equals(anomalyId, RandomContentLogbookAnomalyId, StringComparison.Ordinal))
                return null;
            if (cd.TryGetValue(ContentKeyLogbook, out string? flag) && flag == "1")
            {
                int faction = cd.TryGetValue(ContentKeyFaction, out string? raw) && int.TryParse(raw, out int f)
                    ? Math.Clamp(f, 0, ExpeditionTables.FactionIds.Length - 1)
                    : 0;
                return [(pluginId, LogbookPluginState(faction))];
            }
        }

        // Direct dev /goto into WA 1810..1824 without a MapDevice.Run: still attach Logbook plugin mode cleanly.
        if (request.Map is null && IsLogbookAreaHash(request.Area))
        {
            int fallbackFaction = (int)(request.Seed % (uint)ExpeditionTables.FactionIds.Length);
            return [(pluginId, LogbookPluginState(fallbackFaction))];
        }

        return null;
    }

    /// <summary><see cref="GameEvents.AreaRuleset"/>: attaches <c>Ruleset 116</c> (<c>ExpeditionRules</c>) for Logbook instances
    /// whenever <c>ExpeditionPlugin</c> is present on the area.</summary>
    public static (byte Row, byte? PreloadGroup)? HeaderRuleset(Player player)
    {
        if (!IsLogbookInstance(player)) return null;
        if (MapRunOf(player)?.ContentData is { } cd
            && cd.TryGetValue(ContentKeyAnomalyId, out string? anomalyId)
            && string.Equals(anomalyId, RandomContentLogbookAnomalyId, StringComparison.Ordinal))
            return null;
        if (ExpeditionTables.PluginId is not { } pluginId || ExpeditionTables.RulesetRow is not { } rulesetRow) return null;
        if (ServerLevels.PluginStatesOf(player.Layout.Id, player.Seed) is not { } states || !states.ContainsKey(pluginId))
            return null;
        return (rulesetRow, null);
    }

    // ---- Area Stat Composition -----------------------------------------------------------------------------------------

    /// <summary>
    /// Composes a Logbook run's <see cref="MapMods"/> from ALL chosen <see cref="ExpeditionSagaArea.Implicits"/> and
    /// ALL explicit/crafted/fractured mods on the Logbook item. Guarantees <c>Stat 14744</c>
    /// (<c>map_expedition_saga_contains_boss</c>) and <c>Stat 14803</c>
    /// (<c>map_expedition_saga_additional_terrain_features</c>) land in <c>0x1d</c> area stats so client and server
    /// <c>ExpeditionPlugin</c> generate identical layouts.
    /// </summary>
    public static MapMods ComposeLogbookMods(Item item, ExpeditionSagaArea area, ModCatalog modCatalog)
    {
        var allStats = new Dictionary<uint, int>();
        var implicitStats = new Dictionary<uint, int>();
        var explicitMods = new List<IReadOnlyDictionary<uint, int>>();
        var explicitKinds = new List<int>();

        static void AddModStats(ItemMod mod, ModCatalog catalog, Dictionary<uint, int> target, Dictionary<uint, int>? also)
        {
            if (catalog.ByHash(mod.Hash) is not { } def) return;
            for (int i = 0; i < def.Stats.Count; i++)
            {
                int val = i < mod.Values.Count ? mod.Values[i] : def.Stats[i].Min;
                if (val == 0) continue;
                uint statId = def.Stats[i].Id;
                target[statId] = target.GetValueOrDefault(statId) + val;
                if (also is not null) also[statId] = also.GetValueOrDefault(statId) + val;
            }
        }

        // 1. Chosen ExpeditionSagaArea implicits (including Stat 14744 boss & Stat 14803 additional features).
        foreach (var imp in area.Implicits)
            AddModStats(imp, modCatalog, implicitStats, allStats);

        // 2. Logbook item's own mods (explicit prefixes/suffixes, crafted, fractured, and any item-level implicits).
        foreach (var mod in item.Mods)
        {
            if (mod.Section == ModSection.Implicit)
            {
                AddModStats(mod, modCatalog, implicitStats, allStats);
                continue;
            }
            if (modCatalog.ByHash(mod.Hash) is not { } def) continue;
            var perMod = new Dictionary<uint, int>();
            AddModStats(mod, modCatalog, perMod, allStats);
            if (perMod.Count > 0)
            {
                explicitMods.Add(perMod);
                explicitKinds.Add(def.GenerationType);
            }
        }

        return new MapMods(allStats, item.Quality)
        {
            Implicit = implicitStats,
            ExplicitMods = explicitMods,
            ExplicitModKinds = explicitKinds,
            MapRarity = item.Rarity,
            Corrupted = item.Corrupted,
        };
    }

    // ---- C->S 0x00d9 Logbook Activation --------------------------------------------------------------------------------

    /// <summary>Handles <c>C->S 0x00d9</c> (<c>InstanceExpedition.ActivateLogbookId</c>): validates Hideout ownership and
    /// the Logbook in inv 41, atomically consumes it, builds the Logbook <see cref="MapDevice.Run"/>, and opens 6
    /// <c>MultiplexPortal</c> portals around Dannig with <c>PortalVariation = 169</c>.</summary>
    public static async Task<bool> HandleActivateLogbookAsync(Player player, byte[] bytes)
    {
        if (!InstanceExpedition.TryReadActivateLogbook(bytes, out byte areaIndex)) return false;
        if (!DataLoaded) LoadData();
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;

        Task Tell(string msg) => Send(player, InstanceChat.ChatLine(msg), $"0x0017 expedition logbook: {msg}");

        // 1. Validate own Hideout and that Dannig's Expedition Map UI (0x7b 0x3b) is open.
        if (!OwnHideout(player))
        {
            await Tell("Expedition Logbooks can only be activated in your own Hideout.");
            return true;
        }
        if (player.ModuleWindow != ExpeditionLocker.MapWindow)
            return true;

        // 2. Validate and atomically consume the Logbook from inv 41 (ExpeditionMapMission).
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        InventoryItem? consumed = null;
        ItemCatalog.BaseType? baseType = null;
        ExpeditionSagaData? saga = null;
        ExpeditionSagaArea chosen = default!;
        AreaEntry? areaInfo = null;
        string? reject = null;

        Saves.Atomically(() =>
        {
            var live = items.Items(ExpeditionLocker.MapMissionRow).FirstOrDefault();
            if (live is null)
            {
                reject = "Place an Expedition Logbook into Dannig's Expedition Map slot first.";
                return;
            }
            if (items.IsOffered(live.Id) || live.Item.StackSize != 1)
            {
                reject = "The Expedition Logbook changed before activation; cancelled.";
                return;
            }
            var bt = catalog.ByHash(live.Item.TypeHash) ?? Items.ByHash(live.Item.TypeHash);
            if (bt?.Id != ExpeditionLogbooks.Type)
            {
                reject = "Only a valid Expedition Logbook can be activated here.";
                return;
            }
            var liveSaga = live.Item.ExpeditionSaga;
            if (liveSaga is null || liveSaga.Areas.Count == 0)
            {
                reject = "This Expedition Logbook has no expedition locations.";
                return;
            }
            if (areaIndex >= liveSaga.Areas.Count)
            {
                reject = $"Invalid Expedition location index {areaIndex} (Logbook has {liveSaga.Areas.Count} location(s)).";
                return;
            }
            var liveChosen = liveSaga.Areas[areaIndex];
            if (liveChosen.Faction >= ExpeditionTables.FactionIds.Length)
            {
                reject = "This Expedition location has an unknown faction.";
                return;
            }
            var liveArea = ResolveArea(liveChosen.AreaHash);
            if (liveArea is null)
            {
                reject = $"Unknown Expedition area (0x{liveChosen.AreaHash:x4}).";
                return;
            }
            if (!ServerLevels.Supported.Contains(liveArea.Id))
            {
                reject = ServerLevels.UnsupportedMessage;
                return;
            }
            consumed = items.Remove(ExpeditionLocker.MapMissionRow, live.Id);
            if (consumed is null)
            {
                reject = "The Expedition Logbook changed before activation; cancelled.";
                return;
            }
            baseType = bt;
            saga = liveSaga;
            chosen = liveChosen;
            areaInfo = liveArea;
        });

        if (consumed is null || baseType is null || saga is null || areaInfo is null)
        {
            if (reject is not null) await Tell(reject);
            return true;
        }

        // 3. Build MapDevice run and activate BEFORE sending removal; restore the Logbook if activation throws.
        MapDevice.Activation activation;
        int areaLevel;
        try
        {
            areaLevel = Math.Clamp(
                saga.AreaLevel > 0 ? (int)saga.AreaLevel : (consumed.Item.ItemLevel > 0 ? (int)consumed.Item.ItemLevel : 68),
                1, 100);
            int tier = Math.Clamp(areaLevel - 67, 1, 16);
            var mapArea = new MapDevice.MapArea(areaInfo.Hash16, areaInfo.Id, areaInfo.Name, tier)
            {
                Level = areaLevel,
                UsesAtlas = false,
                TierStats = false,
                IsMapArea = false,
            };
            var mapMods = ComposeLogbookMods(consumed.Item, chosen, catalog.Mods);
            var contentData = new Dictionary<string, string>
            {
                [ContentKeyLogbook] = "1",
                [ContentKeyFaction] = chosen.Faction.ToString(),
                [ContentKeyAreaRow] = areaInfo.WorldAreaRow.ToString(),
                [ContentKeyAreaHash] = areaInfo.Hash16.ToString(),
            };

            var anchor = FindPortalAnchor(player);
            var returnCell = player.Layout.Near(anchor);
            var origin = new MapDevice.Origin(player.Layout.Hash, player.InstanceNumber, returnCell.X, returnCell.Y);

            activation = MapDevice.ActivateTracked(
                CharacterName(player),
                mapArea,
                mapMods,
                itemRow: baseType.Row,
                returnTo: origin,
                entrance: origin,
                bossOption: 0,
                pantheonSoul: null,
                portalCount: MapDevice.PortalCount,
                portalVariation: LogbookPortalVariation,
                contentData: contentData);
        }
        catch
        {
            Saves.Atomically(() => items.Put(ExpeditionLocker.MapMissionRow, consumed));
            throw;
        }
        MapDevice.OpenMap open = activation.Map;
        // The device activation closes the character's (and same-entrance) previous runs; publish each so shaped
        // objectives settle instead of a Logbook silently replacing an unfinished Shaped Region map.
        foreach (var replaced in activation.Closed)
            await GameEvents.NotifyMapClosed(player, replaced);

        // Sync empty inv 41 to the client and clear the Map window state (client hides ExpeditionMapWindow on 0x00d9).
        if (player.ModuleWindow == ExpeditionLocker.MapWindow)
        {
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        uint invId = PlayerInventories.InventoryId(ExpeditionLocker.MapMissionRow);
        try
        {
            await Send(player,
                InstanceItems.InventoryChange(invId, items.NextRevision(ExpeditionLocker.MapMissionRow), [consumed.Id], []),
                $"0x00bf ExpeditionMapMission: consumed Logbook {consumed.Id} for {areaInfo.Name}");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }

        Console.WriteLine($"[expedition] {CharacterName(player)} activated Logbook area[{areaIndex}] {areaInfo.Name} ({areaInfo.Id}, 0x{areaInfo.Hash16:x4}, level {areaLevel}, faction {ExpeditionTables.FactionIds[chosen.Faction]}): 6 portals (variation {LogbookPortalVariation})");

        // 6. Open 6 MultiplexPortal portals around Dannig for every visitor in the Hideout.
        var visitors = HideoutVisitors(player);
        foreach (var visitor in visitors)
        {
            try
            {
                await RemoveExistingPortalsAsync(visitor);
                if (visitor.InstanceNumber == player.InstanceNumber && visitor.Layout.Hash == player.Layout.Hash)
                    await SpawnLogbookPortalsAsync(visitor, open, firstAfterMs: 0, standing: false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
        }
        return true;
    }

    // ---- Hideout Portal Ring Around Dannig -----------------------------------------------------------------------------

    static (int X, int Y) FindPortalAnchor(Player player)
    {
        lock (player.Npcs)
        {
            foreach (var npc in player.Npcs.Values)
                if (npc.Npc.Id is DannigHideoutNpcId or DannigTownNpcId)
                    return (npc.X, npc.Y);
        }
        if (MapDeviceHere(player) is { } device)
            return (device.X, device.Y);
        return player.Walk.Position(AreaTime(player));
    }

    static IEnumerable<Player> HideoutVisitors(Player player) =>
        InGame.Keys.Append(player).Distinct().Where(c => !c.Closed && !c.LeavingArea
            && (c.InstanceNumber == player.InstanceNumber && c.Layout.Hash == player.Layout.Hash
                || string.Equals(c.MapPortalRun?.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase)));

    static async Task RemoveExistingPortalsAsync(Player player)
    {
        Interlocked.Increment(ref player.MapPortalGeneration);
        List<uint> ids;
        lock (player.MapPortals)
        {
            ids = [.. player.MapPortals.Keys];
            player.MapPortals.Clear();
            player.MapPortalRun = null;
        }
        if (ids.Count == 0) return;
        uint deviceId = MapDeviceHere(player)?.Id ?? 0;
        var previousView = ViewOf.Value;
        ViewOf.Value = player;
        try
        {
            await Send(player,
                InstanceMapDevice.Portals(deviceId, [.. ids.Select(id => new InstanceMapDevice.Portal(id, 0))]),
                $"0x008f close {ids.Count} previous portal(s) for Logbook");
            foreach (uint id in ids)
                RemoveAfterDelay(player, id, 0.5, $"remove previous portal 0x{id:x}");
        }
        finally { ViewOf.Value = previousView; }
    }

    /// <summary>Spawns the remaining Logbook portals in a ring around Dannig (or Map Device fallback) with
    /// <c>PortalVariation = 169</c> (<c>S->C 0x008f</c>). Portals register in <see cref="Player.MapPortals"/> so
    /// clicking any portal uses <c>PortalsFeature.UseMapPortal</c> (6-portal consumption, shared instance, party sharing).</summary>
    static Task SpawnLogbookPortalsAsync(Player player, MapDevice.OpenMap open, int firstAfterMs, bool standing)
    {
        var centre = FindPortalAnchor(player);
        uint deviceId = MapDeviceHere(player)?.Id ?? 0;
        lock (player.MapPortals)
            player.MapPortalRun = open;
        int generation = Interlocked.Increment(ref player.MapPortalGeneration);

        bool Current() => !player.Closed && !player.LeavingArea && player.MapPortalGeneration == generation
            && MapDevice.OpenOf(open.Owner)?.Run == open.Run;
        bool Available(int index) => Current() && MapDevice.OpenOf(open.Owner)?.Left.Contains(index) == true;

        uint portalTypeHash = InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath);

        (int X, int Y) Place(int index)
        {
            var cell = MapDevice.PortalCell(centre.X, centre.Y, index, MapDevice.PortalCount, radius: 16);
            return player.Layout.Walkable is { } walk && !walk(cell.X, cell.Y) ? player.Layout.Near(cell) : cell;
        }

        float PortalAngle(int x, int y, int index) =>
            MapDevice.PortalRotation(centre.X, centre.Y, x, y, index) + player.PortalRotationRadians;

        Task CreatePortal(uint id, int x, int y, int index, string log) =>
            SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, portalTypeHash,
                new MapPortalObject(x, y, index, MapPortalType, Open: 1, Rotation: PortalAngle(x, y, index)).Blob()),
                log, wake: true, awaitBirth: false);

        async Task ListAllAsync(string why)
        {
            List<(uint Id, int Index)> ids;
            lock (player.MapPortals)
                ids = [.. player.MapPortals.OrderBy(p => p.Key).Select(p => (p.Key, p.Value.Index))];
            if (ids.Count == 0) return;
            var entries = ids.Select(p => new InstanceMapDevice.Portal(
                p.Id, open.Area.Hash16, open.Owner, player.MapPortalStyle,
                open.PortalVariation != 0 ? open.PortalVariation : LogbookPortalVariation)).ToList();
            await Send(player, InstanceMapDevice.Portals(deviceId, entries, RunBossKilled(open)),
                $"0x008f Logbook portals ({why}): {entries.Count} open to {open.Area.Name} (variation {LogbookPortalVariation})");
        }

        _ = AreaFrames.Start(async () =>
        {
            var previousView = ViewOf.Value;
            ViewOf.Value = player;
            try
            {
                if (firstAfterMs > 0) await AreaDelay(player, firstAfterMs / 1000.0);
                if (!Current()) return;

                if (standing)
                {
                    var placed = new List<(uint Id, int X, int Y, int Index)>();
                    lock (player.MapPortals)
                    {
                        foreach (int index in open.Left.Where(Available))
                        {
                            var (px, py) = Place(index);
                            uint pid = player.TakeObjectId();
                            player.MapPortals[pid] = (px, py, index);
                            placed.Add((pid, px, py, index));
                        }
                    }
                    if (placed.Count == 0) return;
                    await ListAllAsync("standing pre-create");
                    foreach (var (pid, px, py, index) in placed)
                    {
                        lock (player.MapPortals) if (!player.MapPortals.ContainsKey(pid)) continue;
                        await CreatePortal(pid, px, py, index,
                            $"0x02bb Logbook portal 0x{pid:x} (place {index}, standing) to {open.Area.Name} at ({px}, {py})");
                        bool kept;
                        lock (player.MapPortals) kept = player.MapPortals.ContainsKey(pid);
                        if (!kept) await SendWorldRemoval(player, pid, null);
                    }
                    await AreaDelay(player, MapPortalListMs / 1000.0);
                    if (!Current()) return;
                    await ListAllAsync("standing list");
                    await AreaDelay(player, MapPortalRelistMs / 1000.0);
                    if (Current()) await ListAllAsync("standing relist");
                    return;
                }

                int n = 0;
                int interDelayMs = Math.Max(0, MapPortalGapMs - MapPortalListMs);
                foreach (int index in open.Left)
                {
                    if (!Current()) return;
                    if (n++ > 0 && interDelayMs > 0) await AreaDelay(player, interDelayMs / 1000.0);
                    if (!Current() || !Available(index)) continue;
                    uint id = player.TakeObjectId();
                    var (x, y) = Place(index);
                    await CreatePortal(id, x, y, index,
                        $"0x02bb Logbook portal 0x{id:x} (place {index}, {n}/{open.PortalsLeft}) to {open.Area.Name} at ({x}, {y})");
                    bool keep;
                    lock (player.MapPortals)
                    {
                        keep = Available(index);
                        if (keep) player.MapPortals[id] = (x, y, index);
                    }
                    if (!keep) { await SendWorldRemoval(player, id, null); continue; }
                    await AreaDelay(player, MapPortalListMs / 1000.0);
                    if (!Current()) return;
                    await ListAllAsync($"portal {n}/{open.PortalsLeft}");
                }
                if (n == 0) return;
                await AreaDelay(player, MapPortalRelistMs / 1000.0);
                if (Current()) await ListAllAsync("final relist");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
            finally { ViewOf.Value = previousView; }
        });
        return Task.CompletedTask;
    }

    /// <summary>On Hideout ClientReady (return from Logbook or party join, after QuestObjects and PortalsModule have
    /// placed Hideout NPCs and device portals), re-anchors standing Logbook portals around Dannig cleanly via
    /// <see cref="Player.MapPortalGeneration"/>.</summary>
    static async Task OnClientReadyAsync(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        var open = MapDevice.AtEntrance(player.Layout.Hash, player.InstanceNumber);
        if (open is null || open.PortalsLeft <= 0) return;
        if (open.ContentData is null
            || !open.ContentData.TryGetValue(ContentKeyLogbook, out string? flag) || flag != "1"
            || open.ContentData.ContainsKey(ContentKeyAnomalyId))
            return;

        // Only replace PortalsModule's device-ring spawn when Dannig is actually present in this Hideout.
        bool hasDannig = false;
        lock (player.Npcs)
            hasDannig = player.Npcs.Values.Any(n => n.Npc.Id is DannigHideoutNpcId or DannigTownNpcId);
        if (!hasDannig) return;

        await RemoveExistingPortalsAsync(player);
        await SpawnLogbookPortalsAsync(player, open, firstAfterMs: MapPortalEntryMs, standing: true);
    }

    // ---- Dannig Logbook-Insertion Voice Line ---------------------------------------------------------------------------

    /// <summary>Plays Dannig's Logbook-insertion voice line (<c>ExpeditionFactions.Progress1/2/3</c> /
    /// <c>ExpeditionAreas.TextAudio</c>, <c>NPCTextAudio 11906..11926</c>) whenever a Logbook is placed in inv 41.</summary>
    static async Task OnInventoryChangedAsync(Player player, byte row)
    {
        if (row != ExpeditionLocker.MapMissionRow || player.Closed || player.LeavingArea) return;
        var slotItem = ItemsOf(player).Items(ExpeditionLocker.MapMissionRow).FirstOrDefault();
        if (slotItem?.Item.ExpeditionSaga is not { Areas.Count: > 0 } saga) return;
        ushort audioRow = SelectLogbookVoiceLine(saga, ItemsFor(player).Mods);
        if (audioRow == 0) return;
        uint dannigId = 0;
        ushort npcRow = DannigNpcRow;
        lock (player.Npcs)
        {
            foreach (var (id, npc) in player.Npcs)
                if (npc.Npc.Id is DannigHideoutNpcId or DannigTownNpcId)
                {
                    dannigId = id;
                    npcRow = (ushort)npc.Npc.Row;
                    break;
                }
        }
        try
        {
            await Send(player, InstanceNpcs.TextAudio(dannigId, npcRow, audioRow),
                $"0x01c7 Dannig Logbook insertion voice line (NPCTextAudio {audioRow})");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
    }

    /// <summary>Selects Dannig's <c>NPCTextAudio</c> row (<c>11906..11926</c>) for a placed Logbook:
    /// boss implicit (<c>Progress3Final</c>) &gt; Vaal + faction (<c>Progress2Vaal</c>) &gt; faction (<c>Progress1</c>) / area audio.</summary>
    public static ushort SelectLogbookVoiceLine(ExpeditionSagaData saga, ModCatalog modCatalog)
    {
        if (!DataLoaded) LoadData();
        if (saga.Areas.Count == 0) return 0;

        // Priority 1: Boss implicit on any location -> Progress3Final (Olroth/Vorana/Medved/Uhtred).
        foreach (var area in saga.Areas)
        {
            if (area.Faction >= FactionAudios.Length || FactionAudios[area.Faction] is not { } fa) continue;
            bool hasBoss = area.Implicits.Any(m =>
                modCatalog.ByHash(m.Hash)?.Stats.Any(s => s.Id == Stat.MapExpeditionSagaContainsBoss) == true);
            if (hasBoss && fa.Progress3Final != 0) return fa.Progress3Final;
        }

        // Priority 2: Vaal area + faction -> Progress2Vaal.
        foreach (var area in saga.Areas)
        {
            if (area.Faction >= FactionAudios.Length || FactionAudios[area.Faction] is not { } fa) continue;
            if (ResolveArea(area.AreaHash) is { IsVaal: true } && fa.Progress2Vaal != 0)
                return fa.Progress2Vaal;
        }

        // Priority 3: First area's faction Progress1 or area-specific TextAudio.
        var first = saga.Areas[0];
        if (first.Faction < FactionAudios.Length && FactionAudios[first.Faction] is { Progress1: not 0 } firstAudio)
            return firstAudio.Progress1;
        return ResolveArea(first.AreaHash)?.TextAudioRow ?? 0;
    }

    // ---- Resurrect at Checkpoint -> Hideout ----------------------------------------------------------------------------

    static PendingTransfer? ResolveResurrectDestination(Player player, bool inTown)
    {
        if (inTown || !IsLogbookInstance(player)) return null;
        if (MapDevice.ForInstance(player) is { } map && (map.ReturnTo ?? map.Entrance) is { } origin)
        {
            string? owner = HideoutCatalog.ByArea(origin.Area) is not null && !player.Character.Ssf ? map.Owner : null;
            return new PendingTransfer(origin.Area, origin.Instance, false, ArriveAt: (origin.X, origin.Y))
            {
                InstanceOwner = owner,
                TransitionType = InstanceTransfer.TransitionMapPortal,
            };
        }
        return ExpiredMapFallbackTransfer(player) with { TransitionType = InstanceTransfer.TransitionMapPortal };
    }
}

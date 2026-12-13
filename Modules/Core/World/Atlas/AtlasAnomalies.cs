using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// 3.28/3.29 Atlas Anomalies (<c>AtlasNode 166–181</c> ↔ <c>MapDeviceRecipes 74–89</c>): discovery/unlocking on map
/// completion (per-Anomaly LQFs <c>1836–1839, 1842–1853</c> + <c>LQF 1884</c> unlocking Kirac <c>NPCTalk 2325</c>),
/// selecting &amp; opening unlocked Anomaly nodes from the Map Device, removing an Anomaly from the Atlas when its run is entered (or, for those with a reward, when it is taken), and spawning
/// the encounter NPCs and objects (Cadiro, Ipaatiki Vaal Priestess, Nameless Seer, Ventor's Strongbox, Reflecting Mist,
/// Vaal Unique Sacrifice, Untainted Paradise, Overgrown Grove).
/// </summary>
public static partial class AtlasAnomalies
{
    /// <summary><c>LQF 1884 RandomContentAnomalyEncountered</c>: unlocks Kirac <c>NPCTalk 2325</c> ("Anomalies").</summary>
    public const int LqfAnomalyEncountered = 1884;

    public const string CadiroPath = "Metadata/NPC/Epilogue/CadiroVendorRandomContent";
    public const string VaalUniqueDealerPath = "Metadata/NPC/Epilogue/RandomAtlasContent/VaalUniqueDealer";
    public const string NamelessSeerPath = "Metadata/NPC/League/Azmeri/UniqueDealerMaps";
    public const string VentorsStrongboxPath = "Metadata/Chests/StrongBoxes/VentorsBaseBox";
    public const string ReflectingMistPath = "Metadata/Terrain/Leagues/Lake/Objects/CraftingObjectRandomAtlasContent";
    public const string VaalSacrificeDevicePath = "Metadata/Terrain/EndGame/MapAtlasEncounter_VaalUniqueSacrifice/Objects/VaalUniqueSacrificeDevice";

    public const string PerandusArea = "MapAtlasEncounter_Perandus";
    public const string NamelessSeerArea = "MapAtlasEncounter_NamelessSeer";
    public const string ReflectingMistArea = "MapAtlasEncounter_ReflectingMist";
    public const string VaalSacrificeArea = "MapAtlasEncounter_VaalUniqueSacrifice";
    public const string VentorsStrongboxArea = "MapAtlasEncounter_VentorsStrongbox";
    public const string VaalTraderArea = "MapAtlasEncounter_VaalTrader";
    public const string UntaintedParadiseArea = "MapWorldsTropicalIslandUnique";
    public const string OvergrownGroveArea = "HarvestLeagueMemoryLine";
    public const string ExpeditionBluffsArea = "ExpeditionBluffs";
    public const int RandomContentLogbookRecipeRow = 87;
    public const ushort ExpeditionPortalVariation = 169;

    /// <summary>The Anomalies that stay re-openable after entering, until their reward is taken (AtlasNode rows 166 River's
    /// End, 171-173 Forgotten Shrine: Nameless Seer / Vaal Trader; 167 Manor Foyer: Perandus; 170 Gambling District:
    /// Ventor's Strongbox). Every other Anomaly is removed from the Atlas on entry.</summary>
    static readonly HashSet<string> RewardAreas = new(StringComparer.OrdinalIgnoreCase)
        { NamelessSeerArea, VaalTraderArea, PerandusArea, VentorsStrongboxArea };

    const string SelectedTargetKey = "atlas.selectedTarget";

    public sealed record AnomalyDef(
        int NodeRow, string Id, ushort NodeHash16, int Region, int RecipeRow,
        int WorldAreaRow, string AreaId, ushort AreaHash16, string AreaName,
        int AreaLevel, int UnlockLqf, IReadOnlyList<int> ModRows)
    {
        public bool IsMapArea { get; init; }
    }

    static List<AnomalyDef> _anomalies = [];
    static Dictionary<ushort, AnomalyDef> _byNodeHash = [];
    static Dictionary<int, AnomalyDef> _byLqf = [];
    static Dictionary<string, List<AnomalyDef>> _byAreaId = new(StringComparer.OrdinalIgnoreCase);
    static StateMachineData? _ventorsBoxStates;
    static ushort? _expeditionPluginId;
    static byte? _expeditionRulesetRow;
    static IReadOnlyList<ModCatalog.Mod> _logbookImplicits = [];
    static string[] _expeditionFactionTags = [];
    static HashSet<string> _expeditionBluffsTags = new(StringComparer.Ordinal) { "default" };

    sealed class EncounterState
    {
        public bool Spawned;
        public bool EntryConsumed;
        public bool Cleared;
        public int AnomalyLqf;
        public string AnomalyId = "";
        public uint InteractiveObjectId;
        public int ObjX, ObjY;
        public string ObjPath = "";
        /// <summary>By player: the Gold cost of the next Strongbox open they were shown and may now pay with another click.</summary>
        public readonly System.Collections.Concurrent.ConcurrentDictionary<uint, uint> ConfirmedCosts = new();
    }

    static readonly Store<InstanceState, EncounterState> Instances = new();
    static readonly string[] FlagMapOwner = [MemoryTears.QfIsMapOwner];
    static readonly string[] FlagNone = [];

    public static IReadOnlyList<AnomalyDef> All => _anomalies;

    public static AnomalyDef? FindByNodeHash16(ushort hash16) => _byNodeHash.GetValueOrDefault(hash16);
    public static AnomalyDef? FindByLqf(int lqf) => _byLqf.GetValueOrDefault(lqf);

    public static void LoadData()
    {
        var list = new List<AnomalyDef>();
        var byNodeHash = new Dictionary<ushort, AnomalyDef>();
        var byLqf = new Dictionary<int, AnomalyDef>();
        var byArea = new Dictionary<string, List<AnomalyDef>>(StringComparer.OrdinalIgnoreCase);

        if (!ClientTables.Has("AtlasNode") || !ClientTables.Has("MapDeviceRecipes") || !ClientTables.Has("WorldAreas"))
        {
            _anomalies = list; _byNodeHash = byNodeHash; _byLqf = byLqf; _byAreaId = byArea;
            return;
        }

        var atlasRows = ClientTables.Table("AtlasNode").ToList();
        var areaRows = ClientTables.Table("WorldAreas").ToList();
        var recipesByNode = new Dictionary<int, (int Row, int AreaRow, int AreaLevel, int Lqf, int[] Mods)>();
        int rIdx = 0;
        foreach (var r in ClientTables.Table("MapDeviceRecipes"))
        {
            if (r.IntOrNull("AtlasNode") is int nodeRow && nodeRow >= 166)
            {
                recipesByNode[nodeRow] = (
                    rIdx,
                    r.IntOrNull("WorldArea") ?? 0,
                    r.IntOrNull("AreaLevel") ?? 0,
                    r.IntOrNull("__col12") ?? 0,
                    [.. r.Ints("Mods")]);
            }
            rIdx++;
        }

        for (int nRow = 166; nRow < atlasRows.Count; nRow++)
        {
            var n = atlasRows[nRow];
            int lqf = n.IntOrNull("__col37") ?? 0;
            if (lqf <= 0 || lqf >= 1911) continue;
            string id = n.Text("Id") ?? $"Anomaly{nRow}";
            ushort nodeHash = (ushort)(n.IntOrNull("HASH16") ?? 0);
            int region = n.IntOrNull("Region") ?? 0;
            int areaRow = n.IntOrNull("Area2") ?? n.IntOrNull("Area1") ?? -1;
            int recipeRow = -1, areaLevel = 83;
            int[] modRows = [];
            if (recipesByNode.TryGetValue(nRow, out var rec))
            {
                recipeRow = rec.Row;
                if (rec.AreaRow > 0) areaRow = rec.AreaRow;
                if (rec.AreaLevel > 0) areaLevel = rec.AreaLevel;
                if (rec.Lqf > 0 && rec.Lqf < 1911) lqf = rec.Lqf;
                modRows = rec.Mods;
            }
            if (areaRow < 0 || areaRow >= areaRows.Count) continue;
            var wa = areaRows[areaRow];
            string areaId = wa.Text("Id") ?? "";
            ushort areaHash = (ushort)(wa.IntOrNull("HASH16") ?? 0);
            string areaName = wa.Text("Name") ?? id;
            int resolvedLevel = areaLevel > 0 ? areaLevel : (wa.IntOrNull("AreaLevel") is int al and > 0 ? al : 83);
            var def = new AnomalyDef(nRow, id, nodeHash, region, recipeRow, areaRow, areaId, areaHash, areaName, resolvedLevel, lqf, modRows)
            {
                IsMapArea = wa.BoolOrNull("IsMapArea") == true,
            };
            list.Add(def);
            if (nodeHash != 0) byNodeHash[nodeHash] = def;
            byLqf[lqf] = def;
            if (!byArea.TryGetValue(areaId, out var areaList)) byArea[areaId] = areaList = [];
            areaList.Add(def);
        }

        _anomalies = list;
        _byNodeHash = byNodeHash;
        _byLqf = byLqf;
        _byAreaId = byArea;
        _ventorsBoxStates = LoadStateMachine(VentorsStrongboxPath);
        LoadLogbookAnomalyData(areaRows);
    }

    static void LoadLogbookAnomalyData(IReadOnlyList<ClientRow> areaRows)
    {
        _expeditionPluginId = ClientTables.TableOrEmpty("TerrainPlugins")
            .FirstOrDefault(r => r.TextOrNull("Id") == "ExpeditionPlugin") is { Table: not null } plugin
            && plugin.IntOrNull("__col1") is int pid ? (ushort)pid : null;
        _expeditionRulesetRow = ClientTables.TableOrEmpty("Rulesets")
            .FirstOrDefault(r => r.TextOrNull("Id") == "ExpeditionRules") is { Table: not null } ruleset
            && ruleset.Index is >= 0 and <= byte.MaxValue ? (byte)ruleset.Index : null;
        _logbookImplicits = [.. Items.Mods.All.Where(m => m.GenerationType == 23)];

        var tags = ClientTables.TableOrEmpty("Tags").Select(t => t.TextOrNull("Id") ?? "").ToArray();
        string TagAt(int idx) => idx >= 0 && idx < tags.Length ? tags[idx] : "";
        _expeditionFactionTags = [.. ClientTables.TableOrEmpty("ExpeditionFactions")
            .Select(f => TagAt(f.IntOrNull("Tags") ?? -1))];

        var bluffsTags = new HashSet<string>(StringComparer.Ordinal) { "default" };
        foreach (var row in ClientTables.TableOrEmpty("ExpeditionAreas"))
        {
            if (row.IntOrNull("Area") is int waRow && waRow >= 0 && waRow < areaRows.Count
                && string.Equals(areaRows[waRow].TextOrNull("Id"), ExpeditionBluffsArea, StringComparison.OrdinalIgnoreCase))
            {
                foreach (int tIdx in row.Ints("Tags"))
                    if (TagAt(tIdx) is { Length: > 0 } tId) bluffsTags.Add(tId);
                break;
            }
        }
        _expeditionBluffsTags = bluffsTags;
    }

    static StateMachineData? LoadStateMachine(string path) =>
        ClientTables.TableOrNull("object_types") is { Count: > 0 } types && types.First("type", path) is { } row
            ? ObjectTypes.StateMachine(row, ObjectTypes.SharedStates()) : null;

    static StateMachineData VentorsStateMachine() =>
        _ventorsBoxStates ?? new StateMachineData([0, 0, 0, 0], 0, ["opened", "started", "dropping_item", "complete"]);

    public static void Register(string owner)
    {
        RegisterPerandus(owner);
        GameEvents.AreaQuestFlags.Add(owner, TransientAnomalyFlags);
        GameEvents.MapOpening.Add(owner, OnMapOpening);
        InstanceEvents.TerrainPluginStates.Add(owner, PlanLogbookAnomalyTerrain);
        GameEvents.AreaRuleset.Add(owner, LogbookAnomalyRuleset);
        GameEvents.PlayerEntered.Add(owner, OnPlayerEntered);
        GameEvents.ObjectUse.Add(owner, OnObjectUse);
        GameEvents.NpcOption.Add(owner, OnNpcOption);
        GameEvents.NpcDialogueClosing.Add(owner, ClearOfferWindow);
        GameEvents.PlayerLeaving.Add(owner, (player, _) => ClearOfferWindow(player));
        GameEvents.Packet(WorldObjectQuickActionId).Add(owner, TryLockpick);
        GameEvents.Packet(InstanceNpcs.BuyId).Add(owner, HandleOfferBuy);
        GameEvents.Packet(InstanceNpcs.CtrlBuyId).Add(owner, HandleOfferCtrlBuy);
        GameEvents.MonsterKilled.Add(owner, kill => OnMonsterKilled(kill.Player));
        GameEvents.Kill.Add(owner, kill =>
        {
            if (kill.PlayerKill) return;
            if (!_byAreaId.ContainsKey(kill.Player.Layout.Id)) return;
            kill.Later(() => OnMonsterKilled(kill.Player));
        });
    }

    static bool Safehouse(AnomalyDef anomaly) =>
        anomaly.Id.StartsWith("RandomContentBetrayalSafeHouse", StringComparison.Ordinal);

    // Adiyah's contracts and Jun's raids use these same areas without an Atlas invitation.
    static GameEvent<Func<Player, int, int, Dictionary<string, string>?>>? Planner(AnomalyDef anomaly) =>
        anomaly.Id == HeistBlueprintRolls.AnomalyId ? HeistBlueprintRolls.PlanAnomaly
        : Safehouse(anomaly) ? GameHooks.PlanSafehouseAnomaly
        : null;

    static bool IsAnomalyArea(Player player) =>
        _byAreaId.TryGetValue(player.Layout.Id, out var entries)
        && (!entries.Any(a => Planner(a) != null)
            || RunAnomalyLqf(player) is int flag && entries.Any(a => a.UnlockLqf == flag));

    static IReadOnlyList<string> TransientAnomalyFlags(Player player) =>
        IsAnomalyArea(player) && (player.Layout.Id != PerandusArea || PerandusOwner(player))
            && (!_byAreaId[player.Layout.Id].Any(Safehouse)
                || string.Equals(MapDevice.ForInstance(player)?.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase))
            ? FlagMapOwner : FlagNone;

    // ---- Discovery / Unlocking on Map Completion -----------------------------------------------------------------------

    /// <summary>Local policy: each eligible Anomaly of the quadrant rolls independently.</summary>
    public const int ManifestChancePercent = 5;
    public const int MinMapTier = 16;

    static bool Playable(Player p, AnomalyDef anomaly) => ServerLevels.Supported.Contains(anomaly.AreaId)
        && (Planner(anomaly) is not { } plan || plan.For(p).Any());

    /// <summary>Atlas Anomalies manifest after a T16+ map completes in a quadrant a socketed Voidstone elevates.</summary>
    public static bool CanManifest(Player player, int mapTier, int region)
    {
        if (mapTier < MinMapTier || (uint)region >= 4) return false;
        int mask = MapBossFights.CachedVoidstoneMask(PersonalStashOf(player), ItemsFor(player));
        var slots = new HashSet<int>();
        for (int slot = 0; slot < 4; slot++)
            if ((mask & (1 << slot)) != 0) slots.Add(slot);
        return AtlasProgress.IsRegionElevated(region, slots);
    }

    /// <summary>Rolls every not-yet-open Anomaly of <paramref name="region"/> (<c>AtlasNode.Region</c> = the completed
    /// node's quadrant) independently; each one that rolls is unlocked (LQF <c>1836–1839, 1842–1853</c> and
    /// <c>LQF 1884</c>). <paramref name="guaranteed"/> skips the tier/Voidstone gate and the rolls: it unlocks one Anomaly
    /// (any quadrant when <paramref name="region"/> is negative) for tests.</summary>
    public static async Task<IReadOnlyList<AnomalyDef>> TryDiscoverOnMapCompletion(Player player, int region, int mapTier,
        Random? rng = null, bool guaranteed = false)
    {
        if (_anomalies.Count == 0) return [];
        var random = rng ?? Random.Shared;
        if (!guaranteed && !CanManifest(player, mapTier, region)) return [];

        var lqfs = player.Character.LeagueQuestFlags;
        var eligible = _anomalies.Where(a => (region < 0 || a.Region == region) && !lqfs.Contains(a.UnlockLqf) && Playable(player, a)).ToList();
        if (guaranteed)
            eligible = eligible.Count == 0 ? [] : [eligible[random.Next(eligible.Count)]];
        else
            eligible = eligible.Where(_ => random.Next(100) < ManifestChancePercent).ToList();
        foreach (var anomaly in eligible) await UnlockAnomaly(player, anomaly);
        return eligible;
    }

    public static async Task UnlockAnomaly(Player player, AnomalyDef anomaly)
    {
        var toSet = new List<int> { anomaly.UnlockLqf };
        if (!player.Character.LeagueQuestFlags.Contains(LqfAnomalyEncountered))
            toSet.Add(LqfAnomalyEncountered);
        // A new Anomaly never inherits the saved state of an earlier one.
        var stash = PersonalStashOf(player);
        stash.ChangeModuleData(OfferKey(anomaly.UnlockLqf), _ => "");
        if (anomaly.AreaId == VentorsStrongboxArea) ResetVentorsBox(stash);
        var missing = toSet.Where(f => !player.Character.LeagueQuestFlags.Contains(f)).ToList();
        if (missing.Count > 0) await SetLeagueQuestFlags(player, missing, on: true);
        await PlayerOf(player).Tell($"Atlas Anomaly discovered: {anomaly.AreaName} ({anomaly.Id}) is now open on your Atlas.");
    }

    /// <summary>Removes an unlocked Anomaly's LQF from the Atlas.</summary>
    public static async Task<bool> ConsumeAnomaly(Player player, int anomalyLqf)
    {
        if (anomalyLqf <= 0 || !player.Character.LeagueQuestFlags.Contains(anomalyLqf)) return false;
        await SetLeagueQuestFlags(player, [anomalyLqf], on: false);
        return true;
    }

    // ---- Selecting & Opening Unlocked Anomaly Nodes via Map Device -----------------------------------------------------

    static AnomalyDef? ResolveSelectedAnomaly(Player player, ushort requestTarget)
    {
        var lqfs = player.Character.LeagueQuestFlags;
        AnomalyDef? MatchHash(ushort h)
        {
            if (h == 0) return null;
            if (_byNodeHash.TryGetValue(h, out var byNode) && lqfs.Contains(byNode.UnlockLqf))
                return byNode;
            return _anomalies.FirstOrDefault(a => a.AreaHash16 == h && lqfs.Contains(a.UnlockLqf));
        }
        if (MatchHash(requestTarget) is { } direct) return direct;
        string? saved = PersonalStashOf(player).ModuleData(SelectedTargetKey);
        if (ushort.TryParse(saved, out ushort savedHash))
            return MatchHash(savedHash);
        return null;
    }

    static void OnMapOpening(MapOpening request)
    {
        if (request.Campaign) return;
        if (request.Opening is { } checkedOpening)
        {
            if (checkedOpening.Area.Id == UntaintedParadiseArea
                && request.Slots.Any(slot => slot.IsMap && slot.Rarity == ItemRarity.Unique))
            {
                request.Opening = null;
                request.Reason = "Untainted Paradise cannot be activated in the Map Device.";
            }
            return;
        }
        // Anomalies open without placing a map item (MapDeviceRecipes 74..89 use dummy item 3920 and are LQF-gated).
        if (request.Slots.Any(s => s.IsMap)) return;

        var anomaly = ResolveSelectedAnomaly(request.Player, request.Target);
        if (anomaly is null) return;
        // One discovered before the area was known to be unplayable stays on the Atlas but does not open.
        if (!Playable(request.Player, anomaly)) { request.Reason = ServerLevels.UnsupportedMessage; return; }

        bool isLogbookAnomaly = anomaly.RecipeRow == RandomContentLogbookRecipeRow
            || string.Equals(anomaly.Id, "RandomContentLogbook", StringComparison.Ordinal)
            || string.Equals(anomaly.AreaId, ExpeditionBluffsArea, StringComparison.OrdinalIgnoreCase);

        if (isLogbookAnomaly)
        {
            var rng = AreaRng(request.Player);
            int faction = rng.Next(4);
            var logbookMods = RollLogbookAnomalyMods(faction, anomaly.AreaLevel, rng);
            ushort portalVariation = MapDevices.RecipePortalVariation(anomaly.WorldAreaRow);
            if (portalVariation == 0) portalVariation = ExpeditionPortalVariation;
            var logbookArea = new MapDevice.MapArea(anomaly.AreaHash16, anomaly.AreaId, anomaly.AreaName, 16)
            {
                Level = anomaly.AreaLevel,
                UsesAtlas = false,
                TierStats = false,
                IsMapArea = false,
            };
            request.Opening = new MapDevice.Opening(logbookArea, logbookMods)
            {
                PortalVariation = portalVariation,
                ContentData = new Dictionary<string, string>
                {
                    ["atlas.anomalyLqf"] = anomaly.UnlockLqf.ToString(),
                    ["atlas.anomalyId"] = anomaly.Id,
                    ["expedition.logbook"] = "1",
                    ["expedition.faction"] = faction.ToString(),
                    ["expedition.areaRow"] = anomaly.WorldAreaRow.ToString(),
                    ["expedition.areaHash"] = anomaly.AreaHash16.ToString(),
                },
            };
            request.ConsumeSlots = [];
            request.Reason = "";
            PersonalStashOf(request.Player).ChangeModuleData(SelectedTargetKey, _ => "");
            return;
        }

        Dictionary<string, string>? content = null;
        var planner = Planner(anomaly);
        if (planner != null)
        {
            foreach (var (owner, prepare) in planner.Subscribers(request.Player))
                if (GameEventOwners.Guard(owner, nameof(Planner),
                    () => content = prepare(request.Player, anomaly.WorldAreaRow, anomaly.AreaLevel)) && content is not null) break;
            if (content is null) { request.Reason = ServerLevels.UnsupportedMessage; return; }
        }
        content ??= [];
        content["atlas.anomalyLqf"] = anomaly.UnlockLqf.ToString();
        content["atlas.anomalyId"] = anomaly.Id;
        var mods = BuildRecipeMods(anomaly.ModRows);
        var area = new MapDevice.MapArea(anomaly.AreaHash16, anomaly.AreaId, anomaly.AreaName, 16)
        {
            Level = anomaly.AreaLevel,
            // No Atlas passive tree; the recipe mods are the only ones (the device's fragments are not applied).
            UsesAtlas = false,
            IsMapArea = anomaly.IsMapArea,
            TierStats = anomaly.IsMapArea,
        };
        if (anomaly.AreaId == VentorsStrongboxArea && LoadBox(PersonalStashOf(request.Player)).Discovery is { } discovery)
            content[BoxKey] = discovery;
        request.Opening = new MapDevice.Opening(area, mods)
        {
            PortalVariation = planner != null ? MapDevices.RecipePortalVariation(anomaly.WorldAreaRow) : (ushort)0,
            ContentData = content,
        };
        request.ConsumeSlots = [];
        request.Reason = "";
        PersonalStashOf(request.Player).ChangeModuleData(SelectedTargetKey, _ => "");
    }

    /// <summary>Rolls 3 standard Expedition Logbook implicit mods (<c>GenerationType == 23</c>) at <paramref name="level"/>
    /// for <paramref name="faction"/> (0..3) in <c>ExpeditionBluffs</c>, composing their stats (including <c>Stat 14744</c>
    /// / <c>Stat 14803</c> when rolled) into <see cref="MapMods"/>.</summary>
    internal static MapMods RollLogbookAnomalyMods(int faction, int level, Random rng)
    {
        if (_logbookImplicits.Count == 0 && ClientTables.Has("WorldAreas"))
            LoadLogbookAnomalyData(ClientTables.Table("WorldAreas").ToList());
        var tags = new HashSet<string>(_expeditionBluffsTags, StringComparer.Ordinal);
        if ((uint)faction < _expeditionFactionTags.Length && _expeditionFactionTags[faction].Length > 0)
            tags.Add(_expeditionFactionTags[faction]);

        int clampedLevel = Math.Clamp(level > 0 ? level : 83, 1, 100);
        var pool = _logbookImplicits
            .Where(m => m.Level <= clampedLevel && m.MaxLevel >= clampedLevel && m.WeightFor(tags) > 0)
            .ToList();
        var families = new HashSet<int>();
        var sum = new Dictionary<uint, int>();

        for (int i = 0; i < 3; i++)
        {
            var available = pool.Where(m => !m.Families.Any(families.Contains)).ToArray();
            int total = available.Sum(m => m.WeightFor(tags));
            if (total == 0) break;
            int roll = rng.Next(total);
            var chosen = available.First(m => (roll -= m.WeightFor(tags)) < 0);
            var rolled = chosen.Roll(ModSection.Implicit, rng);
            for (int s = 0; s < chosen.Stats.Count; s++)
            {
                int val = s < rolled.Values.Count ? rolled.Values[s] : chosen.Stats[s].Min;
                if (val != 0) sum[chosen.Stats[s].Id] = sum.GetValueOrDefault(chosen.Stats[s].Id) + val;
            }
            families.UnionWith(chosen.Families);
            pool.Remove(chosen);
        }

        return sum.Count == 0 ? MapMods.None : new MapMods(sum) { Implicit = sum };
    }

    static bool IsLogbookAnomalyRun(MapDevice.Run? run) =>
        run?.ContentData is { } cd
        && cd.TryGetValue("atlas.anomalyId", out string? id)
        && string.Equals(id, "RandomContentLogbook", StringComparison.Ordinal);

    static IReadOnlyList<(ushort Plugin, byte[] State)>? PlanLogbookAnomalyTerrain(AreaStatsRequest request)
    {
        if (!IsLogbookAnomalyRun(request.Map) || _expeditionPluginId is not { } pluginId) return null;
        int faction = request.Map!.ContentData!.TryGetValue("expedition.faction", out string? raw)
            && int.TryParse(raw, out int parsed) ? Math.Clamp(parsed, 0, 3) : 0;
        return [(pluginId, [(byte)((faction << 2) | 0x02), 0x00])];
    }

    static (byte Row, byte? PreloadGroup)? LogbookAnomalyRuleset(Player player)
    {
        if (!IsLogbookAnomalyRun(MapRunOf(player))
            || _expeditionRulesetRow is not { } rulesetRow
            || _expeditionPluginId is not { } pluginId)
            return null;
        if (ServerLevels.PluginStatesOf(player.Layout.Id, player.Seed) is not { } states || !states.ContainsKey(pluginId))
            return null;
        return (rulesetRow, null);
    }

    static MapMods BuildRecipeMods(IReadOnlyList<int> modRows)
    {
        if (modRows.Count == 0) return MapMods.None;
        var sum = new Dictionary<uint, int>();
        foreach (int row in modRows)
            if (Items.Mods.Row(row) is { } mod)
                foreach (var stat in mod.Stats)
                    if (stat.Min != 0) sum[stat.Id] = sum.GetValueOrDefault(stat.Id) + stat.Min;
        return sum.Count == 0 ? MapMods.None : new MapMods(sum) { Implicit = sum };
    }

    // ---- Anomaly Encounter Spawns & Interactions -----------------------------------------------------------------------

    static int ResolveInstanceAnomalyLqf(Player player) => RunAnomalyLqf(player) is int lqf ? lqf : FallbackAnomalyLqf(player);

    /// <summary>The Anomaly the device opened for this instance (null when the instance is not an Anomaly run).</summary>
    static int? RunAnomalyLqf(Player player) =>
        MapDevice.ForInstance(player)?.ContentData is { } cd && cd.TryGetValue("atlas.anomalyLqf", out string? raw)
            && int.TryParse(raw, out int lqf) ? lqf : null;

    static int FallbackAnomalyLqf(Player player)
    {
        if (_byAreaId.TryGetValue(player.Layout.Id, out var candidates))
        {
            var active = candidates.FirstOrDefault(a => player.Character.LeagueQuestFlags.Contains(a.UnlockLqf));
            if (active is not null) return active.UnlockLqf;
        }
        return 0;
    }

    static async Task OnPlayerEntered(Player player)
    {
        if (!IsAnomalyArea(player) || player.Instance is not { } instance) return;
        var state = player.Layout.Id == VentorsStrongboxArea
            ? VentorEncounter(player, instance) : Instances.GetOrCreateValue(instance);
        // Entering removes the Anomaly the device opened, for its owner (a guest or another way in never removes one), except
        // those with a reward still to take (consumed when it is taken).
        if (!state.EntryConsumed && MapDevice.ForInstance(player) is { } run && RunAnomalyLqf(player) is int runLqf)
        {
            if (string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase))
            {
                state.EntryConsumed = true;
                // A reloaded instance must not consume another discovery of the same node.
                if (!RewardAreas.Contains(player.Layout.Id) && instance.ContentState.TryAdd("atlas.anomalyEntered", runLqf.ToString()))
                    await ConsumeAnomaly(player, runLqf);
            }
        }
        if (player.Layout.Id == PerandusArea)
        {
            await EnterPerandus(player, state);
            return;
        }
        if (state.Spawned) return;
        state.Spawned = true;
        state.AnomalyLqf = ResolveInstanceAnomalyLqf(player);
        state.AnomalyId = _byLqf.GetValueOrDefault(state.AnomalyLqf)?.Id ?? "";

        var (ex, ey) = player.Layout.Near((player.Layout.SpawnX + 18, player.Layout.SpawnY));
        switch (player.Layout.Id)
        {
            case VaalTraderArea:
                if (global::Game.Npcs.Find(VaalUniqueDealerPath) is { Supported: true } vaalDealer)
                {
                    var sm = (vaalDealer.StateMachine ?? new StateMachineData([0], 0, ["seen"])).Set("seen", 0);
                    await global::Game.SpawnNpc(player, vaalDealer with { StateMachine = sm }, ex, ey, 0f);
                }
                break;

            case NamelessSeerArea:
                if (global::Game.Npcs.Find(NamelessSeerPath) is { Supported: true } seer)
                {
                    var sm = (seer.StateMachine ?? new StateMachineData([0, 0], 0, ["seen", "spawned"]))
                        .Set("seen", 0).Set("spawned", 1);
                    await global::Game.SpawnNpc(player, seer with { StateMachine = sm }, ex, ey, 0f);
                }
                break;

            case VentorsStrongboxArea:
                await SpawnEncounterObject(player, state, VentorsStrongboxPath, ex, ey, VentorsStateMachine());
                break;

            case ReflectingMistArea:
                await SpawnEncounterObject(player, state, ReflectingMistPath, ex, ey,
                    new StateMachineData([0], 0, ["created"]));
                break;

            case VaalSacrificeArea:
                await SpawnEncounterObject(player, state, VaalSacrificeDevicePath, ex, ey,
                    new StateMachineData([0], 0, ["interacted"]));
                break;
        }
    }

    static async Task SpawnEncounterObject(Player player, EncounterState state, string path, int x, int y, StateMachineData sm)
    {
        var info = QuestObjectTypes.Find(path);
        if (info is null || !QuestObject.CanSerialize(info.Components, haveStateMachine: true)) return;
        uint id = player.TakeObjectId();
        var obj = new QuestObject(x, y, info.Components, Rotation: 0f)
        {
            StateMachine = sm,
            Model = info.AnimatedModel,
        };
        if (path == VentorsStrongboxPath)
            obj = VentorAppearance(player, obj, BoxForDisplay(player));
        await global::Game.SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(path), obj.Blob()),
            $"0x02bb create Anomaly object {path.Split('/')[^1]} 0x{id:x} at ({x}, {y})", wake: true);
        state.InteractiveObjectId = id;
        state.ObjX = x;
        state.ObjY = y;
        state.ObjPath = path;
    }

    static async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance) return false;
        if (player.Layout.Id == VentorsStrongboxArea)
        {
            var box = VentorEncounter(player, instance);
            if (box.InteractiveObjectId == 0 || box.InteractiveObjectId != use.TargetId) return false;
            if (!box.Cleared && await WorldOf(player).WalkUpTo(box.ObjX, box.ObjY, 4, requestedAt))
                await OpenVentorsBox(player, box);
            return true;
        }
        if (!Instances.TryGetValue(instance, out var state)) return false;
        if (state.InteractiveObjectId == 0 || use.TargetId != state.InteractiveObjectId || state.Cleared) return false;

        if (!TryBeginObjectWalk(player, requestedAt, state.ObjX, state.ObjY, 4, out var walk)) return true;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || state.Cleared) return true;
        state.Cleared = true;

        if (state.ObjPath == VaalSacrificeDevicePath && QuestObjectTypes.Find(VaalSacrificeDevicePath) is { } sacInfo)
        {
            int smIdx = sacInfo.Components.ToList().IndexOf("StateMachine");
            if (smIdx >= 0)
                await global::Game.SendWorldRecord(player, state.InteractiveObjectId,
                    InstanceEntities.StateMachineUpdate(state.InteractiveObjectId, (byte)smIdx, new StateMachineData([1], 0, ["interacted"])),
                    $"0x02bc VaalUniqueSacrificeDevice 0x{state.InteractiveObjectId:x} interacted=1");
            await DropAnomalyReward(player, state.ObjX, state.ObjY, corrupted: true, mirrored: false, count: 1);
        }
        else if (state.ObjPath == ReflectingMistPath)
        {
            if (QuestObjectTypes.Find(ReflectingMistPath) is { } mistInfo)
            {
                int smIdx = mistInfo.Components.ToList().IndexOf("StateMachine");
                if (smIdx >= 0)
                    await global::Game.SendWorldRecord(player, state.InteractiveObjectId,
                        InstanceEntities.StateMachineUpdate(state.InteractiveObjectId, (byte)smIdx, new StateMachineData([1], 0, ["created"])),
                        $"0x02bc ReflectingMist 0x{state.InteractiveObjectId:x} created=1");
            }
            await DropAnomalyReward(player, state.ObjX, state.ObjY, corrupted: false, mirrored: true, count: 1);
        }
        await ClearInstanceAnomaly(player, state);
        return true;
    }

    static async Task<bool> OnNpcOption(NpcOption option)
    {
        var player = option.Player;
        if (player.Instance is not { } instance || !Instances.TryGetValue(instance, out var state)) return false;

        if (string.Equals(option.Category, "ChooseOneUnique", StringComparison.OrdinalIgnoreCase)
            || option.Row is 3526 or 3529 or 3530)
        {
            if (!state.Cleared)
            {
                // The free unique is picked in the NPC's vendor window; the Anomaly is consumed when one is taken.
                await OpenOfferAsync(player, state, twiceCorrupted: player.Layout.Id == VaalTraderArea);
                return true;
            }
            if (player.TalkingTo != 0)
            {
                player.TalkingTo = 0;
                player.InNpcTalk = false;
                await Send(player, InstanceNpcs.Talk(0), "0x0084 close Anomaly dealer dialogue");
            }
            return true;
        }

        return false;
    }

    /// <summary>Sends Transitionable state 2 (on_transition -> DisableTargetable()) and StateMachine seen=1 (when present)
    /// to the player's private Anomaly dealer NPC after their deal is claimed.</summary>
    static async Task TransitionAnomalyDealerAsync(Player player, string dealerPath)
    {
        uint npcId = 0;
        SpawnedNpc? spawned = null;
        lock (player.Npcs)
        {
            if (player.TalkingTo != 0 && player.Npcs.TryGetValue(player.TalkingTo, out var talking)
                && string.Equals(talking.Npc.Id, dealerPath, StringComparison.Ordinal))
            {
                npcId = player.TalkingTo;
                spawned = talking;
            }
            else
            {
                foreach (var (id, entry) in player.Npcs)
                {
                    if (string.Equals(entry.Npc.Id, dealerPath, StringComparison.Ordinal))
                    {
                        npcId = id;
                        spawned = entry;
                        break;
                    }
                }
            }
        }
        if (npcId == 0 || spawned?.Npc.Components is not { } components) return;
        int transIdx = components.ToList().IndexOf("Transitionable");
        int smIdx = components.ToList().IndexOf("StateMachine");
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            if (transIdx >= 0)
                await global::Game.SendWorldRecord(player, npcId,
                    InstanceEntities.TransitionableUpdate(npcId, (byte)transIdx, 2),
                    $"0x02bc {dealerPath.Split('/')[^1]} 0x{npcId:x} Transitionable=2");
            if (smIdx >= 0 && spawned.Npc.StateMachine is { } sm && sm.IndexOf("seen") >= 0)
                await global::Game.SendWorldRecord(player, npcId,
                    InstanceEntities.StateMachineUpdate(npcId, (byte)smIdx, sm.Set("seen", 1)),
                    $"0x02bc {dealerPath.Split('/')[^1]} 0x{npcId:x} seen=1");
        }
        finally { Program.ViewOf.Value = previous; }
    }

    static async Task OnMonsterKilled(Player player)
    {
        if (player.Instance is not { } instance || !Instances.TryGetValue(instance, out var state) || state.Cleared)
            return;
        // Combat-cleared anomalies (Untainted Paradise, Overgrown Grove, Betrayal Safehouses, Blueprint Wing, Logbook):
        // mark the encounter cleared once no hostile monsters remain alive in the area (the Anomaly itself went when it was entered).
        if (player.Layout.Id is PerandusArea or VaalTraderArea or NamelessSeerArea
            or VentorsStrongboxArea or ReflectingMistArea or VaalSacrificeArea)
            return;
        // Distant packs may still be waiting for a player to approach. Use the area counter's exclusions.
        if (global::Game.LivingMonstersLocked(player) != 0) return;
        state.Cleared = true;
        await ClearInstanceAnomaly(player, state);
    }

    static async Task ClearInstanceAnomaly(Player player, EncounterState state)
    {
        // Only the reward anomalies are still on the Atlas during their run; an old instance must not remove a newer copy.
        if (state.AnomalyLqf <= 0 || !RewardAreas.Contains(player.Layout.Id)) return;
        // From the run's owner (whose Atlas it is), not from whoever took the reward; nothing when the owner is offline or
        // the instance is not a device run.
        if (RunOwner(player) is { } owner) await ConsumeAnomaly(owner, state.AnomalyLqf);
    }

    static Player? RunOwner(Player player)
    {
        if (MapDevice.ForInstance(player)?.Owner is not { Length: > 0 } name) return null;
        return InGame.Keys.FirstOrDefault(c => !c.Closed && !c.LeavingArea
            && string.Equals(CharacterName(c), name, StringComparison.OrdinalIgnoreCase));
    }

    static async Task DropAnomalyReward(Player player, int x, int y, bool corrupted, bool mirrored, int count)
    {
        var rng = global::Game.AreaRng(player);
        var catalog = ItemsFor(player);
        string[] pool = mirrored
            ? ["Metadata/Items/Rings/Ring5", "Metadata/Items/Amulets/Amulet4"]
            : ["Metadata/Items/Currency/CurrencyRerollRare", "Metadata/Items/Currency/CurrencyAddModToRare", "Metadata/Items/Currency/CurrencyCorrupt"];
        for (int i = 0; i < count; i++)
        {
            var type = catalog.Find(pool[rng.Next(pool.Length)])
                ?? catalog.All.FirstOrDefault(t => t.Supported && t.Class == "StackableCurrency");
            if (type is null) continue;
            var item = ItemCatalog.Create(type) with { ItemLevel = 83, Corrupted = corrupted, Mirrored = mirrored };
            if (mirrored) item = RollsFor(player).Roll(item, ItemRarity.Rare, rng) with { Mirrored = true };
            var at = player.Layout.Near((x + i * 2, y));
            var ground = new WorldItemObject(at.X, at.Y, item);
            uint id = player.Instance.Ground.Add(ground, player);
            await global::Game.SendGroundItem(player, id, ground, $"Atlas Anomaly reward ({player.Layout.Id})", justDropped: true);
        }
    }
}

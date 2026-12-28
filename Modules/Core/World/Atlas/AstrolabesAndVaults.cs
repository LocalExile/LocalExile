using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// 3.28/3.29 Astrolabes (<c>BaseItemTypes 5382–5392</c>), Shaped Regions (<c>AtlasMissionTypes</c> 11 rows,
/// <c>S→C 0x01a3</c> section <c>0x10</c> BE, <c>C→S 0x0075</c>/<c>0x0076</c>), and the 4 Memory Vaults
/// (<c>MapWorldsMemoryVault1..4</c>, <c>ThreadsOfTheOriginator</c> Part B, states 0–20).
/// </summary>
public static class AstrolabesAndVaults
{
    public const byte AtlasMemoryRulesetRow = 160;

    public const string EagonTemplarVaultPath = "Metadata/NPC/Epilogue/EagonTemplarVault";
    public const string TemplarVaultDisplayPath = "Metadata/Chests/TemplarVaultDisplay/TemplarVaultRewardDisplay";

    // LeagueQuestFlags for Part B (Astrolabes & Memory Vaults)
    public const int LqfAstrolabeRewardTaken = 714;
    public const int LqfAstrolabeRewardSeen = 715;
    public const int LqfShapedRegionStarted = 716;
    public const int LqfFirstShapedRegionCompleted = 1686;
    public const int LqfTemplarVaultReaction = 1687;
    public const int LqfAllVaultsWitnessed = 1692;
    public const int LqfZanasPlanSeen = 1693;
    public const int LqfOurNextStepsSeen = 1694;
    public const int LqfVaultAvailable = 1717;
    public const int LqfVaultActive = 1759;
    public const int LqfVaultPortalsSeen = 1760;
    public const int LqfAnyVaultWitnessed = 1755;
    public const int LqfTwoVaultsWitnessed = 1756;
    public const int LqfThreeVaultsWitnessed = 1757;

    // Per-vault dialogue & visited LQFs + transient area QFs
    public sealed record VaultDef(
        int Index, string AreaId, string Name, string TransientQf,
        int DialogueLqf, int VisitedLqf, string GlyphNpcId);

    public static readonly IReadOnlyList<VaultDef> Vaults =
    [
        new(0, "MapWorldsMemoryVault1", "Machinist's Vault", "InMemoryVaultIsla",     710, 1701, "Metadata/NPC/Info/GlyphTemplarVaultIsla"),
        new(1, "MapWorldsMemoryVault2", "Zealot's Vault",    "InMemoryVaultVenarius", 711, 1703, "Metadata/NPC/Info/GlyphTemplarVaultVenarius"),
        new(2, "MapWorldsMemoryVault3", "Arkhon's Vault",    "InMemoryVaultValdo",    712, 1704, "Metadata/NPC/Info/GlyphTemplarVaultValdo"),
        new(3, "MapWorldsMemoryVault4", "Scholar's Vault",   "InMemoryVaultZana",     713, 1705, "Metadata/NPC/Info/GlyphTemplarVaultZana"),
    ];

    public sealed record MissionTypeInfo(
        byte Row, string Id, int AstrolabeBaseRow, string AstrolabeItemId,
        IReadOnlyList<(uint StatWireKey, int Value)> Stats, int MinNodes, int MaxNodes);

    public sealed record SavedShapedRegion(
        byte QuadrantId, byte MissionTypeRow, List<string> RemainingNodeIds,
        ushort ModHash16, int[] ModStatValues, int CompletedMaps = 0,
        Dictionary<string, List<SavedShapedMod>>? NodeModifiers = null,
        Guid? HarvestApplication = null, HashSet<ulong>? CompletedHarvestInstances = null)
    {
        public bool FailedObjective { get; init; }
        public Guid? ActiveRun { get; init; }
    }

    readonly record struct HarvestObjective(byte Quadrant, Guid? Application, ulong Instance);

    public sealed record SavedShapedMod(ushort Hash, int[] Values);
    sealed record ShapedModifier(ushort Hash, string? Mission, (uint Id, int Min, int Max)[] Stats);

    public enum NodeApplyKind { None, Astrolabe, MemoryThread }

    public readonly record struct NodeApplyOutcome(
        NodeApplyKind Kind, byte QuadrantId = 0, byte MissionTypeRow = 0, int UnlockLqf = 0, string Label = "");

    const string ShapedRegionsKey = "atlas.shapedRegions";
    const string ShapedQuadrantKey = "atlas.shapedQuadrant";
    const string ShapedNodeKey = "atlas.shapedNode";
    const string HarvestApplicationKey = "atlas.harvestApplication";
    const string HarvestSettledKey = "atlas.harvestSettled";
    const string VaultCursorKey = "atlas.vaultCursor";
    const string PendingVaultsKey = "atlas.pendingVaults";
    const string VaultInstanceStateKey = "atlas.vaultInstance";
    static readonly JsonSerializerOptions VaultJson = new()
    {
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };

    // Kept in AppContext keyed by the Gateway AccountStash object, so a module hot reload shares the same gates with an
    // in-flight older generation instead of racing the stash's module data. Item1 guards stash data; Item2 serializes
    // opening a Memory Vault (kept separate because the device opener notifies MapClosed, whose AbandonShapedMap
    // re-enters the data gate, so the data gate is not held across the opener).
    static ConditionalWeakTable<AccountStash, Tuple<SemaphoreSlim, SemaphoreSlim>> VaultGateTable()
    {
        const string key = "LocalExile.Atlas.VaultGates";
        if (AppContext.GetData(key) is ConditionalWeakTable<AccountStash, Tuple<SemaphoreSlim, SemaphoreSlim>> existing)
            return existing;
        var table = new ConditionalWeakTable<AccountStash, Tuple<SemaphoreSlim, SemaphoreSlim>>();
        AppContext.SetData(key, table);
        return table;
    }

    static Tuple<SemaphoreSlim, SemaphoreSlim> VaultGatesFor(AccountStash stash) =>
        VaultGateTable().GetValue(stash, _ => Tuple.Create(new SemaphoreSlim(1), new SemaphoreSlim(1)));

    static SemaphoreSlim VaultDataGate(AccountStash stash) => VaultGatesFor(stash).Item1;
    static SemaphoreSlim VaultOpenGate(AccountStash stash) => VaultGatesFor(stash).Item2;

    static SemaphoreSlim VaultGate(Player player) => VaultDataGate(PersonalStashOf(player));

    static Dictionary<string, MissionTypeInfo> _byAstrolabeId = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<byte, MissionTypeInfo> _byMissionRow = [];
    static Dictionary<string, int> _memoryThreadRows = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<string, (ushort Hash16, string Name, int Level)> _vaultAreas = new(StringComparer.OrdinalIgnoreCase);
    static (ushort Hash16, int[] StatValues)? _defaultShapedMod;
    static Dictionary<ushort, ShapedModifier> _shapedModifiers = [];
    static Dictionary<byte, ShapedModifier[]> _shapedModifierPools = [];

    sealed record VaultDisplay(int X, int Y, Item Reward, bool Opened);

    sealed class VaultInstanceState
    {
        public bool Spawned;
        public int Choices = 3;
        public uint EagonId;
        public readonly Dictionary<uint, VaultDisplay> Displays = [];
        public bool RewardClaimed;
    }

    sealed class SavedVaultInstance
    {
        public bool Spawned { get; set; }
        public int Choices { get; set; } = 3;
        public uint EagonId { get; set; }
        public bool RewardClaimed { get; set; }
        public List<SavedVaultDisplay> Displays { get; set; } = [];
    }

    sealed class SavedVaultDisplay
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public bool Opened { get; set; }
        public CharacterSaves.SavedItem? Reward { get; set; }
    }

    static readonly Store<InstanceState, VaultInstanceState> VaultInstances = new();
    sealed record StandaloneVaultPortal(string AreaId, uint Id);
    static readonly Store<Player, StandaloneVaultPortal> StandaloneVaultPortals = new();
    static readonly string[] FlagNone = [];

    public static IReadOnlyDictionary<string, MissionTypeInfo> Astrolabes => _byAstrolabeId;

    public static void LoadData()
    {
        var baseIdByRow = new Dictionary<int, string>();
        var threadRows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("BaseItemTypes"))
        {
            int idx = 0;
            foreach (var row in ClientTables.Table("BaseItemTypes"))
            {
                string id = row.Text("Id") ?? "";
                if (id.Length > 0)
                {
                    baseIdByRow[idx] = id;
                    if (id is "Metadata/Items/Currency/FearMemoryThread"
                        or "Metadata/Items/Currency/BenevolenceMemoryThread"
                        or "Metadata/Items/Currency/IgnoranceMemoryThread")
                        threadRows[id] = idx;
                }
                idx++;
            }
        }
        _memoryThreadRows = threadRows;

        var byId = new Dictionary<string, MissionTypeInfo>(StringComparer.OrdinalIgnoreCase);
        var byRow = new Dictionary<byte, MissionTypeInfo>();
        if (ClientTables.Has("AtlasMissionTypes"))
        {
            int idx = 0;
            foreach (var row in ClientTables.Table("AtlasMissionTypes"))
            {
                string id = row.Text("Id") ?? $"Mission{idx}";
                int astrolabeRow = row.IntOrNull("Astrolabe") ?? -1;
                string itemId = baseIdByRow.GetValueOrDefault(astrolabeRow, "");
                int[] statRows = [.. row.Ints("Stats")];
                int[] statVals = [.. row.Ints("StatValues")];
                var stats = new List<(uint, int)>();
                for (int i = 0; i < Math.Min(statRows.Length, statVals.Length); i++)
                    if (statRows[i] >= 0) stats.Add(((uint)statRows[i] + 1, statVals[i]));
                int minNodes = Math.Clamp(row.IntOrNull("__col4") ?? 6, 3, 12);
                int maxNodes = Math.Clamp(row.IntOrNull("__col5") ?? 9, minNodes, 15);
                var info = new MissionTypeInfo((byte)idx, id, astrolabeRow, itemId, stats, minNodes, maxNodes);
                byRow[(byte)idx] = info;
                if (itemId.Length > 0) byId[itemId] = info;
                idx++;
            }
        }
        _byAstrolabeId = byId;
        _byMissionRow = byRow;

        var vaults = new Dictionary<string, (ushort, string, int)>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("WorldAreas"))
        {
            foreach (var row in ClientTables.Table("WorldAreas"))
            {
                string id = row.Text("Id") ?? "";
                if (Vaults.Any(v => string.Equals(v.AreaId, id, StringComparison.OrdinalIgnoreCase))
                    && row.IntOrNull("HASH16") is int hash)
                    vaults[id] = ((ushort)hash, row.Text("Name") ?? id, row.IntOrNull("AreaLevel") ?? 84);
            }
        }
        _vaultAreas = vaults;

        // Pick a valid 1-stat or 2-stat MapZanaInfluenced mod for shaped-region display if present
        _defaultShapedMod = null;
        var modifiers = new Dictionary<ushort, ShapedModifier>();
        foreach (var row in ClientTables.TableOrEmpty("Mods"))
        {
            const string prefix = "EagonMission";
            string? id = row.Text("Id");
            if ((id != "MapZanaInfluenced" && id?.StartsWith(prefix, StringComparison.Ordinal) != true)
                || row.IntOrNull("HASH16") is not int hash || hash == 0) continue;
            var stats = new List<(uint Id, int Min, int Max)>();
            for (int s = 1; s <= 8; s++)
            {
                if (row.IntOrNull($"StatsKey{s}") is not int key || key < 0) continue;
                int min = row.IntOrNull($"Stat{s}Min") ?? 0;
                stats.Add(((uint)key + 1, min, row.IntOrNull($"Stat{s}Max") ?? min));
            }
            if (id == "MapZanaInfluenced")
            {
                _defaultShapedMod = ((ushort)hash, [.. stats.Select(stat => stat.Min)]);
                continue;
            }
            string name = id![prefix.Length..];
            if (name.StartsWith("Map", StringComparison.Ordinal)) name = name[3..];
            string? mission = byRow.Values.FirstOrDefault(type => name.StartsWith(type.Id, StringComparison.Ordinal))?.Id;
            if (stats.Count > 0) modifiers[(ushort)hash] = new((ushort)hash, mission, [.. stats]);
        }
        _shapedModifiers = modifiers;
        _shapedModifierPools = byRow.ToDictionary(pair => pair.Key, pair => modifiers.Values
            .Where(mod => mod.Mission is null || mod.Mission == pair.Value.Id).ToArray());
    }

    public static void Register(string owner)
    {
        GameEvents.AreaQuestFlags.Add(owner, TransientVaultFlags);
        GameEvents.EnterMessages.Add(owner, VaultEnterMessages);
        GameEvents.MapOpening.Add(owner, OnMapOpening);
        GameEvents.MapClosed.Add(owner, AbandonShapedMap);
        GameEvents.AreaTick.Add(owner, HarvestObjectiveBinding);
        GameEvents.PlayerEntered.Add(owner, OnPlayerEntered);
        GameEvents.ObjectUse.Add(owner, OnObjectUse);
        GameEvents.NpcOption.Add(owner, OnNpcOption);
        GameEvents.NpcOptionPicked.Add(owner, OnNpcOptionPicked);
    }

    static IReadOnlyList<string> TransientVaultFlags(Player player)
    {
        var vault = Vaults.FirstOrDefault(v => string.Equals(v.AreaId, player.Layout.Id, StringComparison.OrdinalIgnoreCase));
        return vault is not null ? [vault.TransientQf, MemoryTears.QfIsMapOwner] : FlagNone;
    }

    static IReadOnlyList<(string Log, byte[] Message)> VaultEnterMessages(Player player)
    {
        if (!Vaults.Any(v => string.Equals(v.AreaId, player.Layout.Id, StringComparison.OrdinalIgnoreCase)))
            return [];
        return [($"0x001f ruleset AtlasMemoryRules (row {AtlasMemoryRulesetRow})", InstanceProtocol.AddRuleset(AtlasMemoryRulesetRow))];
    }

    // ---- Shaped Regions Persistence & Wire (S→C 0x01a3 section 0x10) ---------------------------------------------------

    public static List<SavedShapedRegion> LoadShapedRegions(ISavedData data)
    {
        string? json = data.Get(ShapedRegionsKey);
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<SavedShapedRegion>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static void SaveShapedRegions(ISavedData data, IReadOnlyList<SavedShapedRegion> regions) =>
        data.Change(ShapedRegionsKey, _ => JsonSerializer.Serialize(regions));

    static List<byte> PendingVaults(ISavedData data)
    {
        if (data.Get(PendingVaultsKey) is not { } json) return [];
        try { return (JsonSerializer.Deserialize<List<byte>>(json) ?? []).FindAll(q => q < Vaults.Count); }
        catch (JsonException) { return []; }
    }

    static string ChoiceKey(int quadrant) => $"atlas.vaultChoices.{quadrant}";

    static void SavePendingVaults(ISavedData data, List<byte> quadrants) =>
        data.Change(PendingVaultsKey, _ => JsonSerializer.Serialize(quadrants));

    public static IReadOnlyList<AtlasProgress.ShapedRegionWire> ShapedRegionsWire(ISavedData data)
    {
        var saved = LoadShapedRegions(data);
        if (saved.Count == 0) return [];
        var wire = new List<AtlasProgress.ShapedRegionWire>(saved.Count);
        foreach (var region in saved)
        {
            var nodes = new List<AtlasProgress.ShapedNodeWire>(region.RemainingNodeIds.Count);
            foreach (string nodeId in region.RemainingNodeIds)
            {
                if (AtlasProgress.Find(nodeId) is not { } node) continue;
                var mods = new List<AtlasProgress.ShapedNodeModWire>();
                if (region.ModHash16 != 0) mods.Add(new(region.ModHash16, region.ModStatValues));
                foreach (var mod in region.NodeModifiers?.GetValueOrDefault(nodeId) ?? [])
                    if (_shapedModifiers.ContainsKey(mod.Hash)) mods.Add(new(mod.Hash, mod.Values));
                nodes.Add(new AtlasProgress.ShapedNodeWire(node.Hash16, mods));
            }
            if (nodes.Count > 0)
                wire.Add(new AtlasProgress.ShapedRegionWire(region.QuadrantId, region.MissionTypeRow, nodes));
        }
        return wire;
    }

    public static Task SendShapedRegions(Player player)
    {
        var modPlayer = PlayerOf(player);
        var data = WorldOf(modPlayer).AccountData;
        var slots = AtlasFeature.SlotsOf(modPlayer);
        var (tangle, cleansing) = AtlasFeature.PrimordialTrackerCounts(data);
        var regions = ShapedRegionsWire(data);
        return Send(player, AtlasProgress.ShapedRegionsMessage(regions, AtlasProgress.VoidstoneMask(slots), tangle, cleansing,
            AtlasProgress.ScryPairs(data)),
            $"0x01a3 Atlas shaped regions ({regions.Count} active)");
    }

    // ---- Applying Astrolabes & Memory Threads via C→S 0x0075 / 0x0076 --------------------------------------------------

    /// <summary>True when <paramref name="itemId"/> is one of the 11 Astrolabes or 3 Memory Threads applicable to Atlas nodes.</summary>
    public static bool IsAtlasNodeConsumable(string? itemId) =>
        itemId is not null && (_byAstrolabeId.ContainsKey(itemId) || _memoryThreadRows.ContainsKey(itemId));

    /// <summary>The client's text for why an Astrolabe or Memory Thread cannot be applied to <paramref name="node"/>, or null:
    /// ClientStrings ItemError{Astrolabe|Memory}VoidstoneMap for the nodes beyond the Voidstones (the data's Nightmare set,
    /// AtlasNode __col36) and ItemError{Astrolabe|Memory}UniqueMap for a unique map's node.</summary>
    public static string? RefusalFor(AtlasProgress.Node node, string itemId)
    {
        string kind = _byAstrolabeId.ContainsKey(itemId) ? "Astrolabe" : _memoryThreadRows.ContainsKey(itemId) ? "Memory" : "";
        if (kind.Length == 0) return null;
        string? id = node.IsNightmareMap ? $"ItemError{kind}VoidstoneMap" : !node.IsNormalMap || node.IsUniqueMap ? $"ItemError{kind}UniqueMap" : null;
        if (id is null) return null;
        return ClientText(id);
    }

    static string ClientText(string id) =>
        GameServer.Core.ClientTables.TableOrEmpty("ClientStrings")
            .Where(r => r.Text("Id") == id).Select(r => r.Text("Text")).FirstOrDefault() is { Length: > 0 } text ? text : id;

    /// <summary>Applies an Astrolabe or Memory Thread to <paramref name="node"/> inside the atomic <c>0x0075</c>/<c>0x0076</c>
    /// consumption transaction. Returns true if accepted so the caller commits item consumption.</summary>
    public static bool TryApplyInTransaction(ISavedData data, AtlasProgress.Node node, ItemCatalog.BaseType type, out NodeApplyOutcome outcome)
    {
        outcome = default;
        if (RefusalFor(node, type.Id) is { } refusal)
        {
            outcome = new NodeApplyOutcome(NodeApplyKind.None, Label: refusal);
            return false;
        }
        if (_byAstrolabeId.TryGetValue(type.Id, out var mission))
        {
            byte quadrant = (byte)(node.Region is >= 0 and < 4 ? node.Region : 0);
            var regions = LoadShapedRegions(data);
            if (regions.Any(r => r.QuadrantId == quadrant))
            {
                outcome = new NodeApplyOutcome(NodeApplyKind.None, Label: ClientText("ItemErrorAstrolabeActiveRegion"));
                return false;
            }
            if (PendingVaults(data).Contains(quadrant))
            {
                outcome = new NodeApplyOutcome(NodeApplyKind.None, Label: ClientText("ItemErrorAstrolabeUnclaimedVault"));
                return false;
            }

            int mapCount = Random.Shared.Next(mission.MinNodes, mission.MaxNodes + 1);
            var regionNodes = SelectRegionNodes(node, quadrant, mapCount);
            var (modHash, modStats) = _defaultShapedMod ?? ((ushort)0, Array.Empty<int>());
            regions.Add(new SavedShapedRegion(quadrant, mission.Row, regionNodes, modHash, modStats,
                HarvestApplication: IsHarvestMission(mission.Row) ? Guid.NewGuid() : null));
            SaveShapedRegions(data, regions);
            outcome = new NodeApplyOutcome(NodeApplyKind.Astrolabe, quadrant, mission.Row, LqfShapedRegionStarted,
                $"{type.Name} shaped quadrant {quadrant + 1} ({mission.Id}, {regionNodes.Count} maps)");
            return true;
        }

        if (_memoryThreadRows.TryGetValue(type.Id, out int currencyRow))
        {
            var created = MemoryTears.CreateLineFromThread(data, node, currencyRow);
            if (created is null) return false;
            outcome = new NodeApplyOutcome(NodeApplyKind.MemoryThread, UnlockLqf: created.Value.UnlockLqf,
                Label: $"{type.Name} applied at {node.Name}");
            return true;
        }

        return false;
    }

    /// <summary>Sends protocol updates and league quest flags after an atomic <c>0x0075</c>/<c>0x0076</c> application.</summary>
    public static async Task NotifyApplied(Player player, NodeApplyOutcome outcome)
    {
        if (outcome.Kind == NodeApplyKind.Astrolabe)
        {
            if (outcome.UnlockLqf > 0 && !player.Character.LeagueQuestFlags.Contains(outcome.UnlockLqf))
                await SetLeagueQuestFlags(player, [outcome.UnlockLqf]);
            await SendShapedRegions(player);
            await PlayerOf(player).Tell($"Atlas: {outcome.Label}.");
        }
        else if (outcome.Kind == NodeApplyKind.MemoryThread)
        {
            if (outcome.UnlockLqf > 0 && !player.Character.LeagueQuestFlags.Contains(outcome.UnlockLqf))
                await SetLeagueQuestFlags(player, [outcome.UnlockLqf]);
            await MemoryTears.SendMemoryLines(player);
            await PlayerOf(player).Tell($"Atlas: {outcome.Label}.");
        }
    }

    // ---- Running & Completing Maps inside a Shaped Region --------------------------------------------------------------

    static ItemCatalog ItemsForLeague(string? league)
    {
        if (!ServerLeagues.Resolve(null, league, GameServer.Core.Accounts.LeagueCatalog.Startup).HardMode) return Items;
        LoadHardModeData();
        return HardModeItems;
    }

    static AccountStash? OfflineStash(string character) =>
        CharacterSaves.LookupCharacter(character) is { } c && CharacterSaves.AccountOf(character) is { } account
            ? AccountStash.For(AccountStash.Key(account, c.League), ItemsForLeague(c.League)) : null;

    static AccountStash? OnlineOrOfflineStash(string character)
    {
        var online = InGame.Keys.FirstOrDefault(p => !p.Closed &&
            string.Equals(CharacterName(p), character, StringComparison.OrdinalIgnoreCase));
        return online is not null ? PersonalStashOf(online) : OfflineStash(character);
    }

    static ISavedData? OwnerAccountData(Player player)
    {
        string? owner = global::Game.MapRunOf(player)?.Owner ?? MapDevice.ForInstance(player)?.Owner;
        if (owner is null || string.Equals(owner, CharacterName(player), StringComparison.OrdinalIgnoreCase)) return null;
        var stash = OnlineOrOfflineStash(owner);
        return stash is null ? null : new global::Game.ModuleSave(stash.ModuleData, stash.ChangeModuleData);
    }

    static int AbandonVaultChoices(int requested) => requested > 0 ? Math.Clamp(requested, 1, 4) : 2;

    /// <summary>Reward displays for a completed Shaped Region vault. ESTIMATED: 4 for the first two quadrants, 3
    /// after them, and 2 after a failed objective; no client data or patch note gives these counts. The override stat
    /// <c>MapAstrolabeVaultNumberOfRewardsOverride</c> is a server/mod hook (no client mod supplies it) and wins when
    /// positive, clamped to 1–4.</summary>
    static int CompletionVaultChoices(byte quadrant, bool failedObjective, int requested) =>
        requested > 0 ? Math.Clamp(requested, 1, 4)
            : failedObjective ? 2
            : quadrant < 2 ? 4 : 3;

    static async Task AbandonShapedMap(Player observer, MapDevice.OpenMap map)
    {
        if (map.ContentData?.GetValueOrDefault(ShapedNodeKey) is not { } node) return;
        var player = InGame.Keys.FirstOrDefault(p => !p.Closed &&
            string.Equals(CharacterName(p), map.Owner, StringComparison.OrdinalIgnoreCase));
        var stash = player is not null ? PersonalStashOf(player) : OfflineStash(map.Owner);
        if (stash is null) return;
        var data = new global::Game.ModuleSave(stash.ModuleData, stash.ChangeModuleData);
        var gate = VaultDataGate(stash);
        bool changed = false;
        bool completedRegion = false;
        await gate.WaitAsync();
        try
        {
            changed = Saves.Atomically(() =>
            {
                var regions = LoadShapedRegions(data);
                int index = regions.FindIndex(r => r.ActiveRun == map.Run && r.RemainingNodeIds.Contains(node));
                if (index < 0) return false;
                var region = regions[index];
                region.RemainingNodeIds.Remove(node);
                KeepLargestConnectedPart(region.RemainingNodeIds);
                if (region.RemainingNodeIds.Count == 0)
                {
                    regions.RemoveAt(index);
                    var pending = PendingVaults(data);
                    pending.Add(region.QuadrantId);
                    SavePendingVaults(data, pending);
                    // Abandoning the last node counts as a failed Shaped Region objective and offers two displays
                    // (ESTIMATED), unless the server/mod override stat supplies another count.
                    int count = map.Mods.Get(Stat.MapAstrolabeVaultNumberOfRewardsOverride);
                    data.Change(ChoiceKey(region.QuadrantId), _ => AbandonVaultChoices(count).ToString());
                    completedRegion = true;
                    // Only an offline owner is updated directly in the shared stash; online owners go through
                    // SetLeagueQuestFlags so character flags, the 0x02bc packet and quest NPCs all follow.
                    if (player is null) stash.ChangeLeagueQuestFlags([LqfVaultAvailable, LqfFirstShapedRegionCompleted], true);
                }
                else regions[index] = region with { ActiveRun = null, FailedObjective = true };
                SaveShapedRegions(data, regions);
                return true;
            });
            if (changed && completedRegion && player is not null)
            {
                var flags = new List<int> { LqfVaultAvailable };
                if (!player.Character.LeagueQuestFlags.Contains(LqfFirstShapedRegionCompleted))
                    flags.Add(LqfFirstShapedRegionCompleted);
                var missing = flags.Where(f => !player.Character.LeagueQuestFlags.Contains(f)).ToList();
                if (missing.Count > 0) await SetLeagueQuestFlags(player, missing);
            }
        }
        finally { gate.Release(); }
        if (changed && player is not null) await SendShapedRegions(player);
    }

    static void OnMapOpening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { Area.UsesAtlas: true } opening) return;
        if (AtlasProgress.OfArea(opening.Area.Id) is not { } node) return;
        var data = WorldOf(PlayerOf(request.Player)).AccountData;
        var regions = LoadShapedRegions(data);
        var region = regions.FirstOrDefault(r => r.RemainingNodeIds.Contains(node.Id));
        if (region is null || !_byMissionRow.TryGetValue(region.MissionTypeRow, out var mission)) return;
        if (opening.Area.Tier < 16)
        {
            request.Opening = null;
            request.Reason = "An Astrolabe map must be Tier 16 or higher.";
            return;
        }
        if (MapDevice.OpenOf(CharacterName(request.Player)) is { } previous
            && previous.Run == region.ActiveRun && previous.ContentData?.GetValueOrDefault(ShapedNodeKey) == node.Id) return;

        var extra = new Dictionary<uint, int>();
        foreach (var (statKey, val) in mission.Stats)
            extra[statKey] = extra.GetValueOrDefault(statKey) + val;
        extra[Stat.MonsterInAstrolabeMap] = 1;
        if (region.CompletedMaps > 0) extra[Stat.MapAtlasMissionNumCompletedMapsInRegion] = region.CompletedMaps;
        foreach (var mod in region.NodeModifiers?.GetValueOrDefault(node.Id) ?? [])
        {
            if (!_shapedModifiers.TryGetValue(mod.Hash, out var definition)) continue;
            for (int i = 0; i < Math.Min(definition.Stats.Length, mod.Values.Length); i++)
            {
                uint key = definition.Stats[i].Id;
                extra[key] = extra.GetValueOrDefault(key, opening.Mods.Fragments.GetValueOrDefault(key)) + mod.Values[i];
            }
        }

        var content = opening.ContentData is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(opening.ContentData, StringComparer.Ordinal);
        content[ShapedQuadrantKey] = region.QuadrantId.ToString();
        content[ShapedNodeKey] = node.Id;
        request.OnActivated.Add((_, map) =>
        {
            Saves.Atomically(() =>
            {
                var current = LoadShapedRegions(data);
                int index = current.FindIndex(r => r.QuadrantId == region.QuadrantId && r.RemainingNodeIds.Contains(node.Id));
                if (index < 0) return false;
                current[index] = current[index] with { ActiveRun = map.Run };
                SaveShapedRegions(data, current);
                return true;
            });
            return Task.CompletedTask;
        });
        if (region.HarvestApplication is Guid application)
            content[HarvestApplicationKey] = application.ToString("N");

        request.Opening = opening with
        {
            Mods = opening.Mods.WithFragmentStats(extra),
            ContentData = content,
        };
    }

    static SavedShapedRegion AddShapedModifiers(SavedShapedRegion region)
    {
        if (!_shapedModifierPools.TryGetValue(region.MissionTypeRow, out var pool) || pool.Length == 0)
            return region with { CompletedMaps = region.CompletedMaps + 1 };
        var nodeModifiers = new Dictionary<string, List<SavedShapedMod>>(StringComparer.Ordinal);
        foreach (string node in region.RemainingNodeIds)
        {
            var saved = region.NodeModifiers?.GetValueOrDefault(node) is { } previous
                ? new List<SavedShapedMod>(previous) : [];
            var used = saved.Select(mod => mod.Hash).ToHashSet();
            var candidates = pool.Where(mod => !used.Contains(mod.Hash)).ToArray();
            if (candidates.Length > 0)
            {
                var chosen = candidates[Random.Shared.Next(candidates.Length)];
                saved.Add(new(chosen.Hash, [.. chosen.Stats.Select(stat => Random.Shared.Next(stat.Min, stat.Max + 1))]));
            }
            nodeModifiers[node] = saved;
        }
        return region with { CompletedMaps = region.CompletedMaps + 1, NodeModifiers = nodeModifiers };
    }

    static List<string> SelectRegionNodes(AtlasProgress.Node start, byte quadrant, int count)
    {
        var pool = AtlasProgress.Maps.Where(n => n.IsNormalMap && !n.RequiresSpecificItem && n.Region == quadrant)
            .ToDictionary(n => n.Row);
        pool.Remove(start.Row);
        var selected = new List<string> { start.Id };
        var frontier = new List<AtlasProgress.Node>();
        var node = start;
        while (selected.Count < count)
        {
            foreach (int row in node.ConnectionRows)
                if (pool.Remove(row, out var neighbor)) frontier.Add(neighbor);
            if (frontier.Count == 0) break;
            int index = Random.Shared.Next(frontier.Count);
            node = frontier[index];
            frontier.RemoveAt(index);
            selected.Add(node.Id);
        }
        return selected;
    }

    static void KeepLargestConnectedPart(List<string> remaining)
    {
        if (remaining.Count < 2) return;
        var nodes = remaining.Select(AtlasProgress.Find).OfType<AtlasProgress.Node>().DistinctBy(n => n.Row).ToArray();
        var unvisited = nodes.ToDictionary(n => n.Row);
        List<AtlasProgress.Node> largest = [];
        foreach (var node in nodes)
        {
            if (!unvisited.Remove(node.Row)) continue;
            var connected = new List<AtlasProgress.Node> { node };
            for (int i = 0; i < connected.Count; i++)
                foreach (int row in connected[i].ConnectionRows)
                    if (unvisited.Remove(row, out var neighbor)) connected.Add(neighbor);
            if (connected.Count > largest.Count) largest = connected;
        }

        if (largest.Count == 0 || largest.Count == remaining.Count) return;
        var retained = largest.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        remaining.RemoveAll(id => !retained.Contains(id));
    }

    static bool IsHarvestMission(byte row) => _byMissionRow.TryGetValue(row, out var mission)
        && mission.Stats.Any(stat => stat.StatWireKey == Stat.FruitingAstrolabeEnabledMap);

    static Func<Player, double, Task>? HarvestObjectiveBinding(Player player)
    {
        if (player.Instance is not { } instance
            || global::Game.MapRunOf(player) is not { Atlas: true, ContentData: { } content } run
            || run.Mods.Get(Stat.FruitingAstrolabeEnabledMap) <= 0
            || !byte.TryParse(content.GetValueOrDefault(ShapedQuadrantKey), out byte quadrant)
            || content.GetValueOrDefault(ShapedNodeKey) is not { } nodeId
            || AtlasProgress.OfArea(run.Area.Id) is not { } node || node.Id != nodeId)
            return null;

        Guid? application = Guid.TryParseExact(content.GetValueOrDefault(HarvestApplicationKey), "N", out var id)
            ? id : null;
        var objective = new HarvestObjective(quadrant, application, player.InstanceNumber);
        var data = WorldOf(PlayerOf(player)).AccountData;
        if (!LoadShapedRegions(data).Any(region => IsHarvestMission(region.MissionTypeRow)
                && HarvestRegionMatches(region, objective, player)))
            return null;
        string settledKey = $"{HarvestSettledKey}:{CharacterName(player)}";
        double nextCheck = 0;
        return async (member, _) =>
        {
            if (!ReferenceEquals(member.Instance, instance) || instance.ContentState.ContainsKey(settledKey)) return;
            double now = global::Game.AreaTime(member);
            if (now < nextCheck) return;
            nextCheck = now + 0.5;
            if (!GameEvents.SatisfiesMapRewardRequirement(member, Stat.FruitingAstrolabeEnabledMap)) return;

            await ApplyShapedCompletion(member, node, objective);
            instance.ContentState[settledKey] = "1";
        };
    }

    static bool HarvestRegionMatches(SavedShapedRegion region, HarvestObjective objective, Player player) =>
        region.QuadrantId == objective.Quadrant
        && region.CompletedHarvestInstances?.Contains(objective.Instance) != true
        // Only the opener's shaped region is identified by the map's Harvest application. A party member's
        // own shaped region covering the same node still progresses with the map's objective.
        && (region.HarvestApplication == objective.Application
            || !string.Equals(global::Game.MapRunOf(player)?.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase));

    /// <summary>Handles Shaped Region objectives that use the map's normal completion event.</summary>
    public static Task OnMapCompleted(Player player, AtlasProgress.Node node) =>
        ApplyShapedCompletion(player, node, harvest: null);

    static async Task ApplyShapedCompletion(Player player, AtlasProgress.Node node, HarvestObjective? harvest)
    {
        var gate = VaultGate(player);
        await gate.WaitAsync();
        try { await CompleteShapedMap(player, node, harvest); }
        finally { gate.Release(); }
    }

    static async Task CompleteShapedMap(Player player, AtlasProgress.Node node, HarvestObjective? harvest)
    {
        var data = WorldOf(PlayerOf(player)).AccountData;
        bool regionUpdated = false;
        bool regionCompleted = false;
        byte completedQuadrant = 0;
        bool collapseFromDifferentMap = (global::Game.MapModsOf(player)?.Get(Stat.MapShapedRegionCollapsesFromDifferentMap) ?? 0) > 0;

        Saves.Atomically(() =>
        {
            var regions = LoadShapedRegions(data);
            for (int i = 0; i < regions.Count; i++)
            {
                var region = regions[i];
                if (IsHarvestMission(region.MissionTypeRow) != harvest.HasValue) continue;
                if (harvest is null && (global::Game.MapRunOf(player) is not { ContentData: { } content } active
                    || !string.Equals(active.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase)
                    || content.GetValueOrDefault(ShapedNodeKey) != node.Id
                    || content.GetValueOrDefault(ShapedQuadrantKey) != region.QuadrantId.ToString()
                    || region.ActiveRun is Guid expected && expected != active.ActivationId)) continue;
                if (harvest is { } objective && !HarvestRegionMatches(region, objective, player)) continue;

                var remaining = region.RemainingNodeIds;
                if (!remaining.Contains(node.Id)) continue;
                if (collapseFromDifferentMap && remaining.Count > 1)
                {
                    var others = remaining.Where(id => id != node.Id).ToList();
                    remaining.Remove(others[global::Game.AreaRng(player).Next(others.Count)]);
                }
                else remaining.Remove(node.Id);
                KeepLargestConnectedPart(remaining);
                regionUpdated = true;
                if (regions[i].RemainingNodeIds.Count == 0)
                {
                    regionCompleted = true;
                    completedQuadrant = regions[i].QuadrantId;
                    regions.RemoveAt(i);
                    var pending = PendingVaults(data);
                    pending.Add(completedQuadrant);
                    int requested = global::Game.MapModsOf(player)?.Get(Stat.MapAstrolabeVaultNumberOfRewardsOverride) ?? 0;
                    int choices = CompletionVaultChoices(completedQuadrant, region.FailedObjective, requested);
                    data.Change(ChoiceKey(completedQuadrant), _ => choices.ToString());
                    SavePendingVaults(data, pending);
                }
                else
                {
                    if (harvest is { } completed)
                    {
                        var instances = region.CompletedHarvestInstances ?? [];
                        instances.Add(completed.Instance);
                        region = region with { CompletedHarvestInstances = instances };
                    }
                    regions[i] = AddShapedModifiers(region with { ActiveRun = null });
                }
                SaveShapedRegions(data, regions);
                break;
            }
        });

        if (!regionUpdated) return;
        if (regionCompleted)
        {
            var toSet = new List<int> { LqfVaultAvailable };
            if (!player.Character.LeagueQuestFlags.Contains(LqfFirstShapedRegionCompleted))
                toSet.Add(LqfFirstShapedRegionCompleted);
            var missing = toSet.Where(f => !player.Character.LeagueQuestFlags.Contains(f)).ToList();
            if (missing.Count > 0) await SetLeagueQuestFlags(player, missing);
            await PlayerOf(player).Tell($"Shaped Region (quadrant {completedQuadrant + 1}) completed! Speak to Eagon in your Hideout to open a Memory Vault.");
        }
        await SendShapedRegions(player);
    }

    // ---- Eagon NPCTalk 3728 (Apply Astrolabe) & 3729 (Open Memory Vault) -----------------------------------------------

    static async Task<bool> OnNpcOption(NpcOption option)
    {
        var player = option.Player;
        if (string.Equals(option.Category, "ApplyAtlasMission", StringComparison.OrdinalIgnoreCase)
            || option.Row == 3728)
        {
            if (NpcDialogue.ForOption(player).TryClose() is not { } closed) return true;
            await closed.SendClose("0x0084 close Eagon dialogue before opening Atlas");
            await Send(player, InstanceWaypoints.OpenUi(InstanceWaypoints.AtlasScryingUi, 0),
                $"0x007b open Atlas for Astrolabe/Memory Thread application (NPCTalk {option.Row})", still: closed.Current);
            return true;
        }
        if (string.Equals(option.Category, "OpenAtlasMissionVault", StringComparison.OrdinalIgnoreCase)
            || option.Row == 3729)
        {
            var dialogue = NpcDialogue.ForOption(player);
            if (!dialogue.Current()) return true;
            await OpenNextMemoryVault(player);
            await Send(player, InstanceNpcs.Talk(dialogue.Id),
                "0x0084 refresh Eagon dialogue after Memory Vault", still: dialogue.CanList);
            return true;
        }
        return false;
    }

    static async Task<bool> OnNpcOptionPicked(Player player, NpcCatalog.Talk talk)
    {
        // EagonTemplarVault (NPC 714) vault lore dialogues (NPCTalk 3673..3676 -> LQFs 710..713)
        if (talk.Row is >= 3673 and <= 3676)
        {
            int lqf = 710 + (talk.Row - 3673);
            if (!player.Character.LeagueQuestFlags.Contains(lqf))
                await SetLeagueQuestFlags(player, [lqf]);
            await UpdateVaultWitnessMilestones(player);
        }
        return true;
    }

    public static VaultDef SelectNextVault(Player player)
    {
        var data = WorldOf(PlayerOf(player)).AccountData;
        var pending = PendingVaults(data);
        return pending.Count > 0 ? Vaults[pending[0]] : SelectLegacyVault(player, data);
    }

    static VaultDef SelectLegacyVault(Player player, ISavedData data)
    {
        var lqfs = player.Character.LeagueQuestFlags;
        foreach (var vault in Vaults)
            if (!lqfs.Contains(vault.DialogueLqf) && !lqfs.Contains(vault.VisitedLqf))
                return vault;
        int cursor = int.TryParse(data.Get(VaultCursorKey), out int c) ? c : 0;
        var chosen = Vaults[Math.Abs(cursor) % Vaults.Count];
        data.Change(VaultCursorKey, _ => ((cursor + 1) % Vaults.Count).ToString());
        return chosen;
    }

    public static async Task<VaultDef?> OpenNextMemoryVault(Player player)
    {
        var openGate = VaultOpenGate(PersonalStashOf(player));
        await openGate.WaitAsync();
        try { return await OpenPendingVault(player); }
        finally { openGate.Release(); }
    }

    static async Task<VaultDef?> OpenPendingVault(Player player)
    {
        var stash = PersonalStashOf(player);
        var data = new global::Game.ModuleSave(stash.ModuleData, stash.ChangeModuleData);
        var gate = VaultDataGate(stash);
        bool fromRegion;
        VaultDef vault;
        MapDevice.MapArea mapArea;
        await gate.WaitAsync();
        try
        {
            var pending = PendingVaults(data);
            fromRegion = pending.Count > 0;
            if (!fromRegion && !stash.LeagueQuestFlags.Contains(LqfVaultAvailable))
            {
                await PlayerOf(player).Tell("Complete a Shaped Region to unlock a Memory Vault first.");
                return null;
            }
            vault = fromRegion ? Vaults[pending[0]] : SelectLegacyVault(player, data);
            if (fromRegion && (MapDevice.OpenOf(CharacterName(player)) is { PortalsLeft: > 0 } map && map.Area.Id == vault.AreaId
                || StandaloneVaultPortals.TryGetValue(player, out var standalone) && standalone.AreaId == vault.AreaId
                    && global::Game.HasCustomPortal(player, standalone.Id)))
                return vault;
            if (!_vaultAreas.TryGetValue(vault.AreaId, out var areaInfo))
            {
                await PlayerOf(player).Tell($"Memory Vault area {vault.AreaId} is unavailable.");
                return null;
            }
            mapArea = new MapDevice.MapArea(areaInfo.Hash16, vault.AreaId, areaInfo.Name, 16)
            {
                Level = areaInfo.Level,
                UsesAtlas = false,
            };
        }
        finally { gate.Release(); }

        bool opened = false;
        if (MapDevice.OpenPortalsFromDevice is { } opener)
        {
            // The data gate is released across this call: activating the device notifies MapClosed, whose
            // AbandonShapedMap needs the data gate to settle a replaced shaped run.
            opened = await opener(player, mapArea, MapMods.None,
                new Dictionary<string, string> { ["atlas.memoryVault"] = vault.AreaId }, MapDevice.PortalCount) is not null;
        }
        if (!opened)
        {
            var (px, py) = player.Layout.Near((player.Layout.SpawnX + 8, player.Layout.SpawnY));
            if (await global::Game.SpawnCustomPortal(player, px, py, mapArea.Hash16,
                new PortalOptions(UsesLeft: MapDevice.PortalCount, SpawnReturnPortal: true, Owner: CharacterName(player))) is { } portal)
            {
                StandaloneVaultPortals.AddOrUpdate(player, new(vault.AreaId, portal));
                opened = true;
            }
        }
        if (!opened) return null;

        await gate.WaitAsync();
        try
        {
            // A shaped quadrant remains pending until the player actually enters its vault. Recompute pending after
            // the opener: its nested MapClosed may have abandoned a shaped region and granted LqfVaultAvailable with a
            // pending vault, which this legacy path must not clear.
            bool pendingAfter = PendingVaults(data).Count > 0;
            if (!fromRegion && !pendingAfter) await SetLeagueQuestFlags(player, [LqfVaultAvailable], on: false);
            var toSet = new[] { LqfVaultActive, LqfVaultPortalsSeen }
                .Where(f => !player.Character.LeagueQuestFlags.Contains(f)).ToList();
            if (toSet.Count > 0) await SetLeagueQuestFlags(player, toSet, on: true);
        }
        finally { gate.Release(); }
        await PlayerOf(player).Tell($"Eagon opens portals to the {vault.Name}.");
        return vault;
    }

    // ---- Inside Memory Vaults (MapWorldsMemoryVault1..4) ---------------------------------------------------------------

    static VaultInstanceState LoadVaultStateLocked(InstanceState instance, Player player)
    {
        if (VaultInstances.TryGetValue(instance, out var cached)) return cached;
        var state = new VaultInstanceState();
        if (instance.ContentState.TryGetValue(VaultInstanceStateKey, out string? json))
        {
            try
            {
                if (JsonSerializer.Deserialize<SavedVaultInstance>(json, VaultJson) is { } saved)
                {
                    state.Spawned = saved.Spawned;
                    state.Choices = Math.Clamp(saved.Choices, 1, 4);
                    state.EagonId = saved.EagonId;
                    state.RewardClaimed = saved.RewardClaimed;
                    var catalog = ItemsFor(player);
                    foreach (var entry in saved.Displays)
                    {
                        if (entry.Reward is null) continue;
                        try
                        {
                            state.Displays[entry.Id] = new(entry.X, entry.Y,
                                CharacterSaves.FromSaved(entry.Reward, catalog), entry.Opened);
                        }
                        catch (Exception ex) when (ex is UnknownSavedItemException or InvalidOperationException or JsonException or InvalidDataException)
                        {
                            Console.WriteLine($"[atlas] Memory Vault display 0x{entry.Id:x}: saved reward could not be restored: {ex.Message}");
                        }
                    }
                }
            }
            catch (JsonException ex)
            {
                Console.WriteLine($"[atlas] Memory Vault instance state could not be read: {ex.Message}");
            }
        }
        VaultInstances.AddOrUpdate(instance, state);
        return state;
    }

    static void SaveVaultStateLocked(InstanceState instance, VaultInstanceState state, Player player)
    {
        var saved = new SavedVaultInstance
        {
            Spawned = state.Spawned,
            Choices = state.Choices,
            EagonId = state.EagonId,
            RewardClaimed = state.RewardClaimed,
            Displays = [.. state.Displays.Select(pair => new SavedVaultDisplay
            {
                Id = pair.Key,
                X = pair.Value.X,
                Y = pair.Value.Y,
                Opened = pair.Value.Opened,
                Reward = CharacterSaves.ToSaved(pair.Value.Reward, ItemsFor(player).Mods),
            })],
        };
        instance.ContentState[VaultInstanceStateKey] = JsonSerializer.Serialize(saved, VaultJson);
    }

    static async Task OnPlayerEntered(Player player)
    {
        var vault = Vaults.FirstOrDefault(v => string.Equals(v.AreaId, player.Layout.Id, StringComparison.OrdinalIgnoreCase));
        if (vault is null) return;

        int choices = 3;
        var stash = PersonalStashOf(player);
        var data = new global::Game.ModuleSave(stash.ModuleData, stash.ChangeModuleData);
        var gate = VaultDataGate(stash);
        await gate.WaitAsync();
        try
        {
            bool lastVisit = Saves.Atomically(() =>
            {
                var pending = PendingVaults(data);
                if (!pending.Remove((byte)vault.Index)) return false;
                SavePendingVaults(data, pending);
                return pending.Count == 0;
            });
            if (lastVisit) await SetLeagueQuestFlags(player, [LqfVaultAvailable], on: false);
            // Read the persisted count unconditionally: a guest entering first has no pending entry in their own
            // account, so the count comes from the run owner's account (and must not collapse to the default 3 and
            // consume the owner's count when the owner later enters).
            var choiceData = OwnerAccountData(player) ?? data;
            if (int.TryParse(choiceData.Get(ChoiceKey(vault.Index)), out int count))
                choices = Math.Clamp(count, 1, 4);
        }
        finally { gate.Release(); }

        if (player.Character.LeagueQuestFlags.Contains(LqfVaultActive))
            await SetLeagueQuestFlags(player, [LqfVaultActive], on: false);
        var setFlags = new List<int>();
        if (!player.Character.LeagueQuestFlags.Contains(vault.VisitedLqf))
            setFlags.Add(vault.VisitedLqf);
        if (!player.Character.LeagueQuestFlags.Contains(vault.DialogueLqf))
            setFlags.Add(vault.DialogueLqf);
        if (setFlags.Count > 0) await SetLeagueQuestFlags(player, setFlags, on: true);
        await UpdateVaultWitnessMilestones(player);

        if (player.Instance is not { } instance) return;
        VaultInstanceState state;
        lock (instance.ContentState)
        {
            state = LoadVaultStateLocked(instance, player);
            if (state.Spawned) return;
            // Claim the one-time spawn before any await, persisted in the instance so a module reload or re-entry does
            // not spawn a second Eagon/displays set or lose the earned count.
            state.Spawned = true;
            state.Choices = choices;
            SaveVaultStateLocked(instance, state, player);
        }
        choices = state.Choices;

        // 1. Spawn EagonTemplarVault (NPC 714) with StateMachine activated=1, targetable=1
        var (ex, ey) = player.Layout.Near((player.Layout.SpawnX + 14, player.Layout.SpawnY));
        if (global::Game.Npcs.Find(EagonTemplarVaultPath) is { Supported: true } eagonNpc)
        {
            var sm = (eagonNpc.StateMachine ?? new StateMachineData([0, 0], 0, ["activated", "targetable"]))
                .Set("activated", 1)
                .Set("targetable", 1);
            uint eagonId = await global::Game.SpawnNpc(player, eagonNpc with { StateMachine = sm }, ex, ey, 0f);
            lock (instance.ContentState)
            {
                state.EagonId = eagonId;
                SaveVaultStateLocked(instance, state, player);
            }
        }

        // 2. Spawn the earned TemplarVaultRewardDisplay cases with rolled rewards
        if (QuestObjectTypes.Find(TemplarVaultDisplayPath) is { } displayInfo
            && QuestObject.CanSerialize(displayInfo.Components, haveStateMachine: true))
        {
            var rng = global::Game.AreaRng(player);
            (int Dx, int Dy)[] offsets = [(24, -10), (28, 0), (24, 10), (14, 18)];
            foreach (var (dx, dy) in offsets.Take(choices))
            {
                var (cx, cy) = player.Layout.Near((player.Layout.SpawnX + dx, player.Layout.SpawnY + dy));
                var reward = RollVaultReward(player, vault, rng);
                if (reward is null) continue;
                uint id = player.TakeObjectId();
                var obj = new QuestObject(cx, cy, displayInfo.Components, Rotation: 0f)
                {
                    StateMachine = new StateMachineData([0, 0], 0, ["opened", "deactivated"]),
                    RewardDisplay = new RewardDisplayData(reward, null, OpenAttempts: 0),
                };
                lock (instance.ContentState)
                {
                    state.Displays[id] = new(cx, cy, reward, false);
                    SaveVaultStateLocked(instance, state, player);
                }
                await global::Game.SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(TemplarVaultDisplayPath), obj.Blob()),
                    $"0x02bb create TemplarVaultRewardDisplay 0x{id:x} at ({cx}, {cy})", wake: true);
            }
        }
    }

    static readonly string[] ScholarCurrencies =
    [
        "Metadata/Items/Currency/CurrencyRerollRare",
        "Metadata/Items/Currency/CurrencyAddModToRare",
        "Metadata/Items/Currency/CurrencyModValues",
        "Metadata/Items/Currency/CurrencyRemoveMod",
        "Metadata/Items/Currency/CurrencyCorrupt",
    ];

    static Item? RollVaultReward(Player player, VaultDef vault, Random rng)
    {
        var items = ItemsFor(player);
        const byte level = 84;

        Item? Named(string id, int stack = 1) => items.Find(id) is { Supported: true } type
            ? ItemCatalog.Create(type, random: rng) with { ItemLevel = level, StackSize = (ushort)Math.Clamp(stack, 1, Math.Max(1, (int)type.MaxStack)) }
            : null;

        Item? Unique(Func<ItemCatalog.BaseType, bool> matches)
        {
            var drops = DropsFor(player);
            var uniques = UniquesFor(player);
            var pool = uniques.All.Where(u => !u.EncounterOnly && drops.IsDropEligibleUnique(u, level)
                && items.Find(u.BaseTypeId) is { Supported: true } type && matches(type)).ToArray();
            return drops.PickUnique(pool, rng) is { } def && uniques.Create(def, rng) is { } item
                ? item with { ItemLevel = level }
                : null;
        }

        Item? Gem()
        {
            var obtainable = GemSources.DropPool(items);
            var pool = items.All.Where(type => ItemDrops.Droppable(type) && obtainable.Contains(type.Row)
                && items.Gem(type) is { MaxLevel: >= 20, IsSupport: false }).ToArray();
            if (pool.Length == 0) return null;
            var type = pool[rng.Next(pool.Length)];
            return ItemCatalog.Create(type, random: rng) with
            {
                ItemLevel = level, Quality = 20, Corrupted = true,
                GemExperience = items.Gem(type)!.ExperienceFor(21),
            };
        }

        Item? Scarab()
        {
            var pool = items.All.Where(type => type.Id.StartsWith("Metadata/Items/Scarabs/", StringComparison.Ordinal)
                && ItemDrops.Droppable(type) && type.DropLevel <= level).ToArray();
            if (pool.Length == 0) return null;
            return ItemCatalog.Create(pool[rng.Next(pool.Length)], random: rng) with { ItemLevel = level };
        }

        // The Zealot's Vault is where the two drop-restricted supports come from, beside gems, uniques and lenses.
        Item? ZealotReward() => rng.Next(4) switch
        {
            0 => Named(rng.Next(2) == 0 ? "Metadata/Items/Gems/SupportGemGreaterMultistrike" : "Metadata/Items/Gems/SupportGemInvention"),
            1 => Gem(),
            2 => Named(CurrencyEffects.FacetorsLens) is { } lens
                ? lens with { GemExperience = new[] { 350_000_000, 500_000_000, 750_000_000 }[rng.Next(3)] } : null,
            _ => Unique(t => t.Id.StartsWith("Metadata/Items/Armours/", StringComparison.Ordinal) || t.Class is "Ring" or "Amulet" or "Jewel"),
        };

        // The curio weights are server-side. Use the supported catalog and the existing unique weights.
        return vault.AreaId switch
        {
            "MapWorldsMemoryVault1" => (rng.Next(2) == 0
                ? Unique(t => t.Id.StartsWith("Metadata/Items/Weapons/", StringComparison.Ordinal) || t.Class is "Ring" or "Amulet" or "Jewel")
                : null) ?? Named("Metadata/Items/DivinationCards/DivinationCardDeck", 5),
            "MapWorldsMemoryVault2" => ZealotReward() ?? Named("Metadata/Items/Currency/CurrencyGemQuality", 5),
            "MapWorldsMemoryVault3" => (rng.Next(3) == 0 ? Named("Metadata/Items/Currency/CurrencyValdoPuzzleBox")
                : rng.Next(2) == 0 ? Scarab() : Unique(_ => true))
                ?? Named("Metadata/Items/Maps/MapKeyTier16"),
            "MapWorldsMemoryVault4" => Named(ScholarCurrencies[rng.Next(ScholarCurrencies.Length)]),
            _ => null,
        };
    }

    static async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance) return false;
        VaultInstanceState state;
        VaultDisplay? display;
        lock (instance.ContentState)
        {
            state = LoadVaultStateLocked(instance, player);
            if (!state.Displays.TryGetValue(use.TargetId, out var found) || state.RewardClaimed || found.Opened)
                return false;
            display = found;
        }

        if (!TryBeginObjectWalk(player, requestedAt, display.X, display.Y, 4, out var walk)) return true;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        lock (instance.ContentState)
        {
            if (!PlayerActionCurrent(player, action) || state.RewardClaimed) return true;
            if (!state.Displays.TryGetValue(use.TargetId, out var current) || current.Opened) return true;
            display = current;
            state.RewardClaimed = true;
            state.Displays[use.TargetId] = current with { Opened = true };
            SaveVaultStateLocked(instance, state, player);
        }
        var chosen = display;

        var info = QuestObjectTypes.Find(TemplarVaultDisplayPath);
        int smIdx = info?.Components.ToList().IndexOf("StateMachine") ?? -1;
        int displayIdx = info?.Components.ToList().IndexOf("HeistRewardDisplay") ?? -1;
        KeyValuePair<uint, VaultDisplay>[] displays;
        lock (instance.ContentState) displays = [.. state.Displays];
        if (smIdx >= 0 || displayIdx >= 0)
        {
            foreach (var (id, entry) in displays)
            {
                bool isChosen = id == use.TargetId;
                if (smIdx >= 0)
                {
                    var sm = new StateMachineData([0, 0], 0, ["opened", "deactivated"])
                        .Set("opened", isChosen ? 1 : 0)
                        .Set("deactivated", 1);
                    await global::Game.SendWorldRecord(player, id,
                        InstanceEntities.StateMachineUpdate(id, (byte)smIdx, sm),
                        $"0x02bc TemplarVaultRewardDisplay 0x{id:x} opened={isChosen}");
                }
                if (isChosen && displayIdx >= 0)
                    await global::Game.SendWorldRecord(player, id,
                        InstanceEntities.RewardDisplayUpdate(id, (byte)displayIdx, RewardDisplayData.Empty),
                        $"0x02bc TemplarVaultRewardDisplay 0x{id:x} reward cleared");
            }
        }

        var at = player.Layout.Near((chosen.X, chosen.Y));
        var ground = new WorldItemObject(at.X, at.Y, chosen.Reward);
        uint dropId = instance.Ground.Add(ground, player);
        await global::Game.SendGroundItem(player, dropId, ground, "Templar Vault display reward", justDropped: true);
        return true;
    }

    public static async Task UpdateVaultWitnessMilestones(Player player)
    {
        var lqfs = player.Character.LeagueQuestFlags;
        int witnessed = Vaults.Count(v => lqfs.Contains(v.DialogueLqf) || lqfs.Contains(v.VisitedLqf));
        var toSet = new List<int>();
        if (witnessed >= 1) { toSet.Add(LqfAnyVaultWitnessed); toSet.Add(LqfTemplarVaultReaction); }
        if (witnessed >= 2) toSet.Add(LqfTwoVaultsWitnessed);
        if (witnessed >= 3) toSet.Add(LqfThreeVaultsWitnessed);
        if (witnessed >= 4) toSet.Add(LqfAllVaultsWitnessed);
        var missing = toSet.Where(f => !lqfs.Contains(f)).Distinct().ToList();
        if (missing.Count > 0) await SetLeagueQuestFlags(player, missing, on: true);
    }
}

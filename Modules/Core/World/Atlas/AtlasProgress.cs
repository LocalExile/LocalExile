using System.Text.Json;
using GameServer.Modding;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The Atlas's completed maps (21-hideouts.md §4). The client keeps them in two AtlasNode sets of its instance, rebuilt
/// with every area: S→C 0x1a3 replaces them from two row masks, S→C 0x1a4 adds one node. A node in the second set is drawn
/// completed and opens its Connections. A map is completed when that area's last WorldAreas boss dies in it
/// (Atziri, the Maven's Nucleus, Sirus); MapDeviceRecipes nodes (Shaper, Elder, Maven …) are included. The module
/// saves the AtlasNode Ids per account and league.
/// </summary>
public static class AtlasProgress
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadAtlasProgressData()
    {
        Loaded = Load("data");
    }

    public sealed record Node(int Row, string Id, ushort Hash16, string Name, IReadOnlySet<string> Areas, IReadOnlySet<string> Bosses,
        IReadOnlySet<string> FinalBosses, IReadOnlySet<ushort> AreaHashes)
    {
        public bool IsNormalMap { get; init; }
        public bool IsUniqueMap { get; init; }
        /// <summary>A unique map that gives an Atlas passive point: <see cref="IsUniqueMap"/> and its area has the
        /// <c>unique_map</c> tag (the 18 Atlas unique maps; not Cortex or the Distant Memories, whose areas have
        /// <c>synthesis_area</c> instead); every <see cref="IsUniqueMap"/> node when the data has no such tag.
        /// The client's panel counts every completed <see cref="IsUniqueMap"/> node.</summary>
        public bool GivesUniqueMapPoint { get; init; }
        public bool RequiresSpecificItem { get; init; }
        public bool IsNightmareMap { get; init; }
        /// <summary>The node has a bonus objective (<c>AtlasNode.__col29</c>, the 100 regular maps). The client counts
        /// every node in its bonus set as an Atlas Objective (0x1409938b0), so only these are sent as
        /// bonus-completed.</summary>
        public bool HasBonusObjective { get; init; }
        /// <summary>True when Maven can witness this Atlas node for Atlas1..5 invitations (<c>AtlasNode.__col28</c>).</summary>
        public bool IsWitnessable { get; init; }
        public int Region { get; init; } = -1;
        internal int[] ConnectionRows { get; init; } = [];
    }

    const string CompletedKey = "completed", BonusKey = "atlas.bonusCompleted", ScryKeyPrefix = "atlas.scry.";

    /// <summary>The masks' rows: the client reads 22 bytes and keeps rows below 170 (the Atlas's maps; later rows are
    /// RandomContent nodes).</summary>
    const int MaskRows = 170, MaskBytes = 22;

    static (IReadOnlyList<Node> Maps, IReadOnlySet<int> OnAtlas, IReadOnlyDictionary<string, Node> ByArea,
        IReadOnlyList<(int Row, int Region, int[] Connections)> VoidstoneCorners) Loaded = default!;

    public static IReadOnlyList<Node> Maps => Loaded.Maps;

    /// <summary>Every AtlasNode row the client draws (NotOnAtlas false, row &lt; 170), including voidstone
    /// sockets and pinnacle bosses.</summary>
    public static IReadOnlySet<int> OnAtlasRows => Loaded.OnAtlas;

    public static Node? Find(string idOrName) => Maps.FirstOrDefault(n =>
        n.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase) || n.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));

    public static Node? FindByHash16(ushort hash16) => Maps.FirstOrDefault(n => n.Hash16 == hash16);

    public static Node? FindByAreaHash16(ushort areaHash16) =>
        Maps.FirstOrDefault(n => n.AreaHashes.Contains(areaHash16)) ?? FindByHash16(areaHash16);

    public static Node? OfArea(string areaId) =>
        Loaded.ByArea is { } byArea && byArea.TryGetValue(areaId, out var node) ? node : null;

    /// <summary>True when <paramref name="monster"/> is one of the node's final bosses (the final phase of a phased
    /// boss such as Atziri, Sirus, Maven, or Shakari; or any boss in a simultaneous multi-boss room).</summary>
    public static bool CompletesMap(Node node, MonsterInfo monster) =>
        node.FinalBosses.Contains(monster.VarietyId);

    /// <summary>True when <paramref name="monster"/> is one of <paramref name="node"/>'s final bosses and no other
    /// living or dormant final boss remains in <paramref name="area"/>.</summary>
    public static bool CompletesMap(Node node, MonsterInfo monster, GameArea? area)
    {
        if (!CompletesMap(node, monster)) return false;
        if (area is null) return true;
        if (monster.VarietyId == BossForms.PortLast && BossForms.PortShellRemaining(area)) return false;
        foreach (var remaining in area.Monsters.Values.Concat(area.DormantRoster.Values))
        {
            if (!remaining.Hostile || remaining.Dead || remaining.Life <= 0) continue;
            if (monster.ObjectId != 0 && remaining.ObjectId == monster.ObjectId) continue;
            if (remaining.Variety is { Id.Length: > 0 } variety && node.FinalBosses.Contains(variety.Id))
                return false;
        }
        return true;
    }

    static HashSet<string> ReadIds(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    public static IReadOnlySet<string> Completed(ISavedData data) => ReadIds(data.Get(CompletedKey));

    // Characters from before bonus objectives already received credit for their completions.
    public static IReadOnlySet<string> BonusCompleted(ISavedData data) =>
        ReadIds(data.Get(BonusKey) ?? data.Get(CompletedKey));

    /// <summary>Completed bonus objectives as the client counts them: bonus-completed nodes with
    /// <see cref="Node.HasBonusObjective"/> (at most 100). Unique and Nightmare maps have their own lines.</summary>
    public static int BonusObjectives(ISavedData data)
    {
        var bonus = BonusCompleted(data);
        return Maps.Count(node => node.HasBonusObjective && bonus.Contains(node.Id));
    }

    internal static void ApplyCompletionQuantity(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { Area.UsesAtlas: true } opening
            || OfArea(opening.Area.Id) is not { IsNormalMap: true, RequiresSpecificItem: false }) return;
        int count = BonusObjectives(Program.WorldOf(Program.PlayerOf(request.Player)).AccountData);
        if (count < 4) return;

        uint key = Stat.MapUnscaledItemDropQuantityPlusPct;
        int quantity = opening.Mods.Fragments.GetValueOrDefault(key) + count / 4;
        request.Opening = opening with { Mods = opening.Mods.WithFragmentStat(key, quantity) };
    }

    static void PreserveExistingCredit(ISavedData data)
    {
        if (data.Get(BonusKey) is not null) return;
        string completed = data.Get(CompletedKey) ?? "";
        data.Change(BonusKey, old => old is null ? completed : null);
    }

    public static bool MeetsBonusObjective(MapDevice.Run map) => MeetsBonusObjectiveAtTier(map, map.Area.Tier);

    static bool MeetsBonusObjectiveAtTier(MapDevice.Run map, int tier)
    {
        var mods = map.Mods;
        if (mods.MapRarity == ItemRarity.Unique) return true;
        return tier switch
        {
            >= 1 and <= 5 => mods.MapRarity >= ItemRarity.Magic,
            >= 6 and <= 10 => mods.MapRarity >= ItemRarity.Rare,
            >= 11 and <= 16 => mods.MapRarity >= ItemRarity.Rare && mods.Corrupted,
            _ => false,
        };
    }

    /// <summary>Node-aware bonus objective check: Tier 17 Nightmare maps grant their Atlas point on completion without
    /// requiring corruption (they are always uncorrupted rare Nightmare maps).</summary>
    public static bool MeetsBonusObjective(MapDevice.Run map, Node? node) =>
        node?.IsNightmareMap == true || MeetsBonusObjectiveAtNode(map, node);

    /// <summary>A non-unique map below the node's natural tier earns no bonus objective (poewiki, Atlas of Worlds 3.26.0).</summary>
    static bool MeetsBonusObjectiveAtNode(MapDevice.Run map, Node? node)
    {
        if (node is not { IsNormalMap: true, RequiresSpecificItem: false }
            || global::Game.MapDevices?.Atlas?.ByHash16(map.Area.Hash16) is not { Tier: > 0 } layout)
            return MeetsBonusObjectiveAtTier(map, map.Area.Tier);
        if (map.Mods.MapRarity != ItemRarity.Unique && map.Area.Tier < layout.Tier) return false;
        return MeetsBonusObjectiveAtTier(map, layout.Tier);
    }

    /// <summary>Saves the nodes as completed; false when they all were.</summary>
    public static bool Complete(ISavedData data, IEnumerable<Node> nodes)
    {
        PreserveExistingCredit(data);
        return Add(data, CompletedKey, nodes);
    }

    public static bool CompleteBonus(ISavedData data, IEnumerable<Node> nodes)
    {
        PreserveExistingCredit(data);
        return Add(data, BonusKey, nodes);
    }

    static bool Add(ISavedData data, string key, IEnumerable<Node> nodes) => data.Change(key, old =>
    {
        var ids = ReadIds(old);
        int before = ids.Count;
        ids.UnionWith(nodes.Select(n => n.Id));
        return ids.Count == before ? null : string.Join(',', ids.Order(StringComparer.Ordinal));
    });

    public static bool Reset(ISavedData data) => Saves.Atomically(() =>
    {
        PreserveExistingCredit(data);
        bool clearedMaps = data.Change(CompletedKey, old => string.IsNullOrEmpty(old) ? null : "");
        bool clearedBonuses = data.Change(BonusKey, old => string.IsNullOrEmpty(old) ? null : "");
        bool clearedLinks = ScryLinks(data).Count > 0 && data.Change("atlas.scryLinks", _ => "{}");
        return clearedMaps || clearedBonuses || clearedLinks;
    });

    public static bool Uncomplete(ISavedData data, Node node)
    {
        PreserveExistingCredit(data);
        bool RemoveFrom(string key) => data.Change(key, old =>
        {
            var ids = ReadIds(old);
            if (!ids.Remove(node.Id)) return null;
            return string.Join(',', ids.Order(StringComparer.Ordinal));
        });
        bool removedCompleted = RemoveFrom(CompletedKey);
        bool removedBonus = RemoveFrom(BonusKey);
        return removedCompleted || removedBonus;
    }

    // Published review builds stored each donor's destination separately. Import those links once.
    static Dictionary<string, string> ScryLinks(ISavedData data)
    {
        const string key = "atlas.scryLinks";
        string? json = data.Get(key);
        if (json is not null) return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        var links = new Dictionary<string, string>();
        foreach (var node in Maps)
            if (data.Get(ScryKeyPrefix + node.Id) is { Length: > 0 } destination)
                links[node.Id] = destination;
        data.Change(key, _ => JsonSerializer.Serialize(links));
        return links;
    }

    public static bool SetScry(ISavedData data, Node from, Node to) => Saves.Atomically(() =>
    {
        var links = ScryLinks(data);
        if (links.GetValueOrDefault(from.Id) == to.Id) return false;
        foreach (var key in links.Where(pair => pair.Key == to.Id || pair.Value == from.Id || pair.Value == to.Id)
            .Select(pair => pair.Key).ToArray())
            links.Remove(key);
        links[from.Id] = to.Id;
        data.Change("atlas.scryLinks", _ => JsonSerializer.Serialize(links));
        return true;
    });

    public static bool RemoveScry(ISavedData data, Node node) => Saves.Atomically(() =>
    {
        var links = ScryLinks(data);
        var donor = links.ContainsKey(node.Id) ? node.Id : links.FirstOrDefault(p => p.Value == node.Id).Key;
        if (donor is null) return false;
        links.Remove(donor);
        data.Change("atlas.scryLinks", _ => JsonSerializer.Serialize(links));
        return true;
    });

    public static IReadOnlyList<(ushort From, ushort To)> ScryPairs(ISavedData data) => Saves.Atomically(() =>
        ScryLinks(data).Select(pair => (From: Find(pair.Key), To: Find(pair.Value)))
            .Where(pair => pair.From is not null && pair.To is not null)
            .Select(pair => (pair.From!.Hash16, pair.To!.Hash16)).ToArray());

    public static string? ScryTarget(ISavedData data, Node from) =>
        Saves.Atomically(() => ScryLinks(data).GetValueOrDefault(from.Id));

    public static void ApplyScry(MapOpening request)
    {
        if (request.Opening is not { Area.UsesAtlas: true } opening || OfArea(opening.Area.Id) is not { } target) return;
        const uint twoAreas = Stat.MapDivinationCardsInAreaAreFromTwoDifferentAreas;
        if (opening.Mods.Get(twoAreas) > 0 || global::Game.AtlasStats(request.Player).GetValueOrDefault(twoAreas) > 0)
        {
            var sources = Maps.Where(node => node.IsNormalMap && !node.RequiresSpecificItem && node.Row != target.Row)
                .Select(node => node.Areas.FirstOrDefault())
                .OfType<string>()
                .Where(area => !target.Areas.Contains(area))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (sources.Length >= 2)
            {
                var rng = global::Game.AreaRng(request.Player);
                int first = rng.Next(sources.Length);
                int second = rng.Next(sources.Length - 1);
                if (second >= first) second++;
                request.Opening = opening with
                {
                    Area = opening.Area with
                    {
                        DivinationCardArea = sources[first],
                        SecondaryDivinationCardArea = sources[second],
                    },
                };
                return;
            }
        }

        var data = Program.WorldOf(Program.PlayerOf(request.Player)).AccountData;
        string? donor = Saves.Atomically(() => ScryLinks(data).FirstOrDefault(p => p.Value == target.Id).Key);
        if (donor is not null && Find(donor)?.Areas.FirstOrDefault() is { } sourceArea)
            request.Opening = opening with { Area = opening.Area with { DivinationCardArea = sourceArea } };
    }

    /// <summary>S→C 0x01a5: incremental Voidstone T16 region-mask delta for one socketed/unsocketed slot (0..3).</summary>
    public static byte[] VoidstoneDeltaMessage(int slot, bool socketed) =>
        InstanceMapDevice.AtlasVoidstoneDelta((byte)RegionBit(slot), socketed);

    /// <summary>S→C 0x1a3 +0x70 bit for a Voidstone slot: the client tests AtlasNode.Region, not AtlasVoidstoneSlots
    /// order. Maven (slot 0) sits in region 2, Elder (1) in 1, Tangled (2) in 3, Cleansing Fire (3) in 0. Sending
    /// slot-as-bit only raised the Elder / top-right quadrant.</summary>
    public static int RegionBit(int slot) => AtlasCatalog.VoidstoneRegion(slot);

    /// <summary>True when <paramref name="region"/> (AtlasNode.Region 0..3) is elevated to Tier 16 by a socketed Voidstone
    /// (or all four Voidstones are socketed).</summary>
    public static bool IsRegionElevated(int region, IReadOnlySet<int> socketedSlots)
    {
        if (socketedSlots.Count >= 4) return true;
        if ((uint)region >= 4) return false;
        foreach (int slot in socketedSlots)
            if (RegionBit(slot) == region) return true;
        return false;
    }

    /// <summary>S→C 0x1a3 +0x70 (instance +0xd0f8). Bits 0–3 are the four Atlas regions: a stone in that region's
    /// socket raises those maps' minimum tier to 16. Bit 4 is the same for every regular map (VoidstoneSlot none →
    /// drawer index 4). Only occupied sockets are set, so an empty socket still accepts C→S 0xf6.</summary>
    public static byte VoidstoneMask(IReadOnlySet<int> slots)
    {
        byte mask = 0;
        foreach (int slot in slots)
        {
            int bit = RegionBit(slot);
            if ((uint)bit < 4) mask |= (byte)(1 << bit);
        }
        if (slots.Count >= 4) mask |= 0x10;
        return mask;
    }

    /// <summary>Minimal S→C 0x01a3 (<c>sections = 0</c>): updates the Eater/Exarch 28-map witness counters
    /// (+0xc408 / +0xc409), Voidstone mask (+0xd0f8), and Scried Map Pairs without touching map completion, bonus,
    /// or Maven witnessed sets (matching retail's live witness increment; 3.29 case 0x7f unconditionally replaces
    /// Scried pairs on every 0x01a3, so callers with saved scry links must pass <paramref name="scryPairs"/>).</summary>
    public static byte[] TrackerDeltaMessage(byte voidstones = 0, byte tangleCount = 0, byte cleansingCount = 0) =>
        TrackerDeltaMessage(voidstones, tangleCount, cleansingCount, scryPairs: null);

    public static byte[] TrackerDeltaMessage(byte voidstones, byte tangleCount, byte cleansingCount,
        IReadOnlyList<(ushort From, ushort To)>? scryPairs) =>
        AtlasState(tangleCount, cleansingCount, voidstones, 0x00, scryPairs ?? []).ToArray();

    /// <summary>S→C 0x1a3 with empty masks. The client rebuilds its instance per area and treats a filled 0x1a3 as a
    /// burst of completions (chat / notifications); this only clears the two AtlasNode sets. Completed maps then go
    /// out as 0x1a4. <paramref name="voidstones"/> is the +0xd0f8 T16 region mask and is kept across a progress reset.
    /// <paramref name="tangleCount"/> (+0xc408) and <paramref name="cleansingCount"/> (+0xc409) are the Eater of Worlds
    /// and Searing Exarch 28-map tracker counts (0..28).</summary>
    public static byte[] EmptyMessage(byte voidstones = 0, byte tangleCount = 0, byte cleansingCount = 0, bool clearWitnessed = false) =>
        clearWitnessed
            ? [0x01, 0xa3, tangleCount, cleansingCount, voidstones, 0x07, 0, .. new byte[MaskBytes], .. new byte[MaskBytes], 0]
            : [0x01, 0xa3, tangleCount, cleansingCount, voidstones, 0x03, 0, .. new byte[MaskBytes], .. new byte[MaskBytes]];

    internal static bool IsPastMasks(Node node) => node.Row >= MaskRows;

    internal static IEnumerable<Node> CompletionsPastMasks(IReadOnlySet<string> completed) =>
        Maps.Where(n => IsPastMasks(n) && completed.Contains(n.Id));

    static void SetBit(byte[] mask, int row)
    {
        if ((uint)row < MaskRows) mask[row >> 3] |= (byte)(1 << (row & 7));
    }

    /// <summary>One active Memory Line entry for S→C 0x01a3 section 0x08 (all fields big-endian).</summary>
    public readonly record struct MemoryLineWire(
        uint LineId, ushort StartNodeHash16, ushort MemoryLineTypeHash16, byte CurrentStepIndex, byte TotalSteps);

    /// <summary>One mod on a Shaped Region Atlas node for S→C 0x01a3 section 0x10 (Mods.HASH16 BE + CompactInt stats).</summary>
    public readonly record struct ShapedNodeModWire(ushort ModHash16, IReadOnlyList<int> StatValues);

    /// <summary>One Atlas node inside a Shaped Region for S→C 0x01a3 section 0x10 (AtlasNode.HASH16 BE + mods).</summary>
    public readonly record struct ShapedNodeWire(ushort AtlasNodeHash16, IReadOnlyList<ShapedNodeModWire> Mods);

    /// <summary>One Astrolabe Shaped Region for S→C 0x01a3 section 0x10 (quadrant 0..3, AtlasMissionTypes row 0..10, nodes).</summary>
    public readonly record struct ShapedRegionWire(byte QuadrantId, byte AtlasMissionTypeRow, IReadOnlyList<ShapedNodeWire> Nodes);

    /// <summary>S→C 0x1a3: u8 → +0xc408 (Tangle/Eater 28-map count), u8 → +0xc409 (Cleansing Fire/Exarch 28-map count),
    /// u8 → +0xd0f8 (Voidstone T16 quadrant mask), u8 sections (bit 0: first mask, bit 1: second mask, bit 2: Maven
    /// witnessed WorldAreas.HASH16 u16 LE, bit 3: Memory Lines, bit 4: Astrolabe Shaped Regions), then always 0x141faaa80
    /// (u8 count of scrying map pairs) and the selected sections in bit order. The first mask carries completed maps and
    /// revealed corners (+0xd030: clears fog and opens connected maps), the second carries bonus-completed maps
    /// (+0xd070: draws the bonus completion frame and drives the bonus counter), section 0x04 carries Maven witnessed areas (+0xcff0), section 0x08
    /// carries Memory Lines, and section 0x10 carries Astrolabe Shaped Regions.</summary>
    public static byte[] FullMessage(IReadOnlySet<string> completed, byte voidstones = 0, byte tangleCount = 0, byte cleansingCount = 0) =>
        FullMessage(completed, completed, voidstones, tangleCount, cleansingCount);

    public static byte[] FullMessage(IReadOnlySet<string> completed, IReadOnlySet<string> bonusCompleted,
        byte voidstones = 0, byte tangleCount = 0, byte cleansingCount = 0,
        IReadOnlyList<(ushort From, ushort To)>? scryPairs = null,
        IReadOnlyCollection<ushort>? witnessedAreas = null,
        IReadOnlyList<MemoryLineWire>? memoryLines = null,
        IReadOnlyList<ShapedRegionWire>? shapedRegions = null)
    {
        var revealed = new byte[MaskBytes];
        var done = new byte[MaskBytes];
        foreach (var node in Maps)
        {
            if (completed.Contains(node.Id)) SetBit(revealed, node.Row);
            if (node.HasBonusObjective && bonusCompleted.Contains(node.Id)) SetBit(done, node.Row);
        }
        // The client draws each quadrant extension only when its Voidstone socket is in the first mask.
        foreach (var corner in Loaded.VoidstoneCorners)
        {
            bool socketed = (uint)corner.Region < 4 && (voidstones & (1 << corner.Region)) != 0;
            if (socketed || corner.Connections.Any(row => (revealed[row >> 3] & (1 << (row & 7))) != 0))
                SetBit(revealed, corner.Row);
        }

        byte sections = 0x03;
        if (witnessedAreas is not null) sections |= 0x04;
        if (memoryLines is not null) sections |= 0x08;
        if (shapedRegions is not null) sections |= 0x10;
        var w = AtlasState(tangleCount, cleansingCount, voidstones, sections, scryPairs ?? [])
            .Bytes(revealed)
            .Bytes(done);
        if (witnessedAreas is not null) WriteWitnessedAreas(w, witnessedAreas);
        if (memoryLines is not null) WriteMemoryLines(w, memoryLines);
        if (shapedRegions is not null) WriteShapedRegions(w, shapedRegions);
        return w.ToArray();
    }

    /// <summary>S→C 0x1a3 replacing only section 0x04 (Maven witnessed WorldAreas.HASH16, little-endian).</summary>
    public static byte[] WitnessedMessage(IReadOnlyCollection<ushort> witnessedAreas,
        byte voidstones = 0, byte tangleCount = 0, byte cleansingCount = 0, IReadOnlyList<(ushort From, ushort To)>? scryPairs = null)
    {
        var w = AtlasState(tangleCount, cleansingCount, voidstones, 0x04, scryPairs ?? []);
        WriteWitnessedAreas(w, witnessedAreas);
        return w.ToArray();
    }

    /// <summary>S→C 0x01a3 carrying only section 0x08 (active Memory Lines) without touching map completion masks.</summary>
    public static byte[] MemoryLinesMessage(IReadOnlyList<MemoryLineWire> memoryLines,
        byte voidstones = 0, byte tangleCount = 0, byte cleansingCount = 0,
        IReadOnlyList<(ushort From, ushort To)>? scryPairs = null)
    {
        var w = AtlasState(tangleCount, cleansingCount, voidstones, 0x08, scryPairs ?? []);
        WriteMemoryLines(w, memoryLines);
        return w.ToArray();
    }

    /// <summary>S→C 0x01a3 carrying only section 0x10 (Astrolabe Shaped Regions) without touching map completion masks.</summary>
    public static byte[] ShapedRegionsMessage(IReadOnlyList<ShapedRegionWire> shapedRegions,
        byte voidstones = 0, byte tangleCount = 0, byte cleansingCount = 0,
        IReadOnlyList<(ushort From, ushort To)>? scryPairs = null)
    {
        var w = AtlasState(tangleCount, cleansingCount, voidstones, 0x10, scryPairs ?? []);
        WriteShapedRegions(w, shapedRegions);
        return w.ToArray();
    }

    // Section 0x04 (0x141fab1b0 → 0x14215c880): u8 count, count × u16 LE WorldAreas.HASH16.
    static void WriteWitnessedAreas(GameServer.Core.Protocol.Login.LoginWriter w, IReadOnlyCollection<ushort> witnessedAreas)
    {
        int count = Math.Min(witnessedAreas.Count, byte.MaxValue);
        w.U8((byte)count);
        int written = 0;
        foreach (ushort areaHash in witnessedAreas)
        {
            if (written++ >= count) break;
            w.U8((byte)(areaHash & 0xff)).U8((byte)(areaHash >> 8));
        }
    }

    static void WriteMemoryLines(GameServer.Core.Protocol.Login.LoginWriter w, IReadOnlyList<MemoryLineWire> lines)
    {
        int count = Math.Min(lines.Count, byte.MaxValue);
        w.U8((byte)count);
        for (int i = 0; i < count; i++)
        {
            var line = lines[i];
            w.U32(line.LineId)
             .U16(line.StartNodeHash16)
             .U16(line.MemoryLineTypeHash16)
             .U8(line.CurrentStepIndex)
             .U8(line.TotalSteps);
        }
    }

    static void WriteShapedRegions(GameServer.Core.Protocol.Login.LoginWriter w, IReadOnlyList<ShapedRegionWire> regions)
    {
        int regionCount = Math.Min(regions.Count, byte.MaxValue);
        w.U8((byte)regionCount);
        for (int r = 0; r < regionCount; r++)
        {
            var region = regions[r];
            int nodeCount = Math.Min(region.Nodes.Count, byte.MaxValue);
            w.U8(region.QuadrantId)
             .U8(region.AtlasMissionTypeRow)
             .U8((byte)nodeCount);
            for (int n = 0; n < nodeCount; n++)
            {
                var node = region.Nodes[n];
                int modCount = Math.Min(node.Mods.Count, byte.MaxValue);
                w.U16(node.AtlasNodeHash16).U8((byte)modCount);
                for (int m = 0; m < modCount; m++)
                {
                    var mod = node.Mods[m];
                    w.U16(mod.ModHash16);
                    foreach (int value in mod.StatValues)
                        InstanceProtocol.CompactInt(w, value);
                }
            }
        }
    }

    // The pair list is always present, including when no completion-mask section is being replaced.
    internal static GameServer.Core.Protocol.Login.LoginWriter AtlasState(byte tangleCount, byte cleansingCount, byte voidstones, byte sections,
        IReadOnlyList<(ushort From, ushort To)> pairs)
    {
        var w = new GameServer.Core.Protocol.Login.LoginWriter().U16(0x01a3).U8(tangleCount).U8(cleansingCount).U8(voidstones)
            .U8(sections).U8(checked((byte)pairs.Count));
        foreach (var (from, to) in pairs) w.U16(from).U16(to);
        return w;
    }

    /// <summary>0x1a4 flags bit 0: retail 3.30 sets it on the nodes that came with an Atlas point (capture 204225).</summary>
    public const byte NodePointFlag = 0x01;

    /// <summary>S→C 0x1a4: u16 BE AtlasNode HASH16, u8 tangleCount (+0xc408), u8 cleansingCount (+0xc409),
    /// u8 flags (bit 0: <see cref="NodePointFlag"/>, bit 1: bonus completed, only on a
    /// <see cref="Node.HasBonusObjective"/> node, bit 2: Maven witnessed).</summary>
    public static byte[] NodeMessage(Node node, bool bonus = true, bool witnessed = false, byte tangleCount = 0, byte cleansingCount = 0) =>
        [0x01, 0xa4, (byte)(node.Hash16 >> 8), (byte)node.Hash16, tangleCount, cleansingCount,
            (byte)((bonus && node.HasBonusObjective ? 0x02 : 0) | (witnessed ? 0x04 : 0))];

    static (IReadOnlyList<Node> Maps, IReadOnlySet<int> OnAtlas, IReadOnlyDictionary<string, Node> ByArea,
        IReadOnlyList<(int Row, int Region, int[] Connections)> VoidstoneCorners) Load(string folder)
    {
        if (!ClientTables.Has("AtlasNode") || !ClientTables.Has("WorldAreas"))
            return ([], new HashSet<int>(), new Dictionary<string, Node>(StringComparer.Ordinal), []);
        int uniqueMapTag = ClientTables.Has("Tags") && ClientTables.Table("WorldAreas").HasColumn("Tags")
            ? ClientTables.Table("Tags").Where(r => r.Text("Id") == "unique_map")
                .Select(r => r.Index).DefaultIfEmpty(-1).First()
            : -1;
        var areaRows =
            new List<(string Id, string Name, ushort Hash16, int[] Bosses, int AreaLevel, bool UniqueMapTag)>();
        var a = ClientTables.Table("WorldAreas");
        foreach (var row in a)
            areaRows.Add((row.Text("Id") ?? "", row.Text("Name") ?? "",
                (ushort)(row.IntOrNull("HASH16") ?? 0),
                [.. row.Ints("Bosses_MonsterVarietiesKeys")],
                row.IntOrNull("AreaLevel") ?? 0,
                uniqueMapTag >= 0 && row.Ints("Tags").Contains(uniqueMapTag)));
        var byRow = new Dictionary<int, (string Id, ushort Hash16, string Name, HashSet<int> Areas)>();
        void Add(int r, string id, ushort hash, string name, IEnumerable<int> areaIndexes)
        {
            if (r < 0) return;
            if (!byRow.TryGetValue(r, out var cur))
                byRow[r] = cur = (id, hash, name, []);
            foreach (int i in areaIndexes)
                if (i >= 0 && i < areaRows.Count) cur.Areas.Add(i);
        }
        var onAtlas = new HashSet<int>();
        var voidstoneCorners = new List<(int Row, int Region, int[] Connections)>();
        var nTable = ClientTables.Table("AtlasNode");
        {
            int index = 0;
            var atlas = nTable.ToList();
            foreach (var row in atlas)
            {
                int r = index++;
                if (row.Bool("NotOnAtlas")) continue;
                // Above the masks, stock anomalies are tracked by AtlasAnomalies through league quest flags.
                if (r >= MaskRows && row.IntOrNull("__col37") is > 0 and <= Quests.League.Count) continue;
                if (r < MaskRows) onAtlas.Add(r);
                if (r < MaskRows && row.IntOrNull("VoidstoneSlot") is >= 0 and < 4)
                    voidstoneCorners.Add((r, row.IntOrNull("Region") ?? -1,
                        [.. row.Ints("Connections").Where(connection => (uint)connection < MaskRows)]));
                bool map = row.Bool("IsNormalMap") || row.Bool("IsUniqueMap");
                int[] rowAreas = [.. new[] { "Area1", "Area2" }
                    .Select(c => row.IntOrNull(c) ?? -1)
                    .Where(i => i >= 0 && i < areaRows.Count).Distinct()];
                string id = row.Text("Id") ?? "";
                if (map && rowAreas.Length > 0)
                    Add(r, id, (ushort)row.Int("HASH16"), areaRows[rowAreas[0]].Name, rowAreas);
                else if (id == "ValdoMap")
                    Add(r, id, (ushort)row.Int("HASH16"), "Valdo's Oubliette", []);
            }
            if (ClientTables.Has("MapDeviceRecipes"))
            {
                foreach (var row in ClientTables.Table("MapDeviceRecipes"))
                {
                    if (row.IntOrNull("AtlasNode") is not int r || row.IntOrNull("WorldArea") is not int areaIndex) continue;
                    if (r < 0 || r >= atlas.Count || areaIndex <= 0 || areaIndex >= areaRows.Count) continue;
                    var atlasRow = atlas[r];
                    if (atlasRow.Bool("NotOnAtlas")) continue;
                    // Above the masks, stock anomaly recipes are tracked by AtlasAnomalies through league quest flags.
                    if (r >= MaskRows && atlasRow.IntOrNull("__col37") is > 0 and <= Quests.League.Count) continue;
                    Add(r, atlasRow.Text("Id") ?? "", (ushort)atlasRow.Int("HASH16"),
                        areaRows[areaIndex].Name is { Length: > 0 } named ? named : atlasRow.Text("Id") ?? "",
                        [areaIndex]);
                }
            }
        }
        var bossInfo = new Dictionary<int, (string Id, string Name)>();
        foreach (int boss in byRow.Values.SelectMany(n => n.Areas.SelectMany(i => areaRows[i].Bosses)))
            bossInfo[boss] = ("", "");
        if (bossInfo.Count > 0 && ClientTables.Has("MonsterVarieties"))
        {
            var v = ClientTables.Table("MonsterVarieties");
            int count = v.Count;
            foreach (int row in bossInfo.Keys.ToList())
                bossInfo[row] = row >= 0 && row < count
                    ? (v[row].Text("Id") ?? "", v[row].Text("Name") ?? "")
                    : ("", "");
        }
        string Variety(int row) => bossInfo.TryGetValue(row, out var info) ? info.Id : "";
        string BossName(int row) => bossInfo.TryGetValue(row, out var info) ? info.Name : "";
        static bool IsPhasedBossList(string areaId, List<(string Id, string Name)> list) =>
            list.Count > 1 && (MapBossFights.Current?.PhaseOf(areaId) is not null
                || (list.Count == 2 && list[0].Name.Length > 0
                    && string.Equals(list[0].Name, list[1].Name, StringComparison.Ordinal)));
        List<Node> maps = [.. byRow.OrderBy(kv => kv.Key).Select(kv =>
        {
            var n = kv.Value;
            var bosses = n.Areas.SelectMany(i => areaRows[i].Bosses).Select(Variety).Where(id => id.Length > 0)
                .ToHashSet(StringComparer.Ordinal);
            var finals = new HashSet<string>(StringComparer.Ordinal);
            foreach (int i in n.Areas)
            {
                var list = areaRows[i].Bosses.Select(row => (Id: Variety(row), Name: BossName(row)))
                    .Where(b => b.Id.Length > 0).ToList();
                if (list.Count == 0) continue;
                string area = areaRows[i].Id;
                if (area == BossForms.MaelstromArea && list.Any(b => b.Id == BossForms.MaelstromSecond))
                    finals.Add(BossForms.MaelstromSecond);
                else if (area == BossForms.PortArea && list.Any(b => b.Id == BossForms.PortLast)) finals.Add(BossForms.PortLast);
                else if (IsPhasedBossList(area, list)) finals.Add(list[^1].Id);
                else foreach (var b in list) finals.Add(b.Id);
            }
            var atlasRow = nTable[kv.Key];
            bool isNormal = atlasRow.Bool("IsNormalMap");
            bool isUnique = atlasRow.Bool("IsUniqueMap");
            bool requiresSpecific = atlasRow.Bool("RequiresSpecificItem");
            int maxAreaLevel = n.Areas.Count > 0 ? n.Areas.Max(i => areaRows[i].AreaLevel) : 0;
            bool isNormalBonus = atlasRow.Has("__col29") ? atlasRow.Bool("__col29") : isNormal && !requiresSpecific;
            bool isNightmare = atlasRow.Has("__col36")
                ? atlasRow.Bool("__col36") && !isNormalBonus
                : isNormal && requiresSpecific && maxAreaLevel >= 84;
            bool isWitnessable = atlasRow.Has("__col28") ? atlasRow.Bool("__col28") : isNormal && !requiresSpecific;
            return new Node(kv.Key, n.Id, n.Hash16, n.Name,
                n.Areas.Select(i => areaRows[i].Id).ToHashSet(StringComparer.Ordinal),
                bosses, finals.Count > 0 ? finals : bosses,
                n.Areas.Select(i => areaRows[i].Hash16).Where(h => h != 0).ToHashSet())
            {
                IsNormalMap = isNormal,
                IsUniqueMap = isUnique,
                GivesUniqueMapPoint = isUnique && (uniqueMapTag < 0 || n.Areas.Any(i => areaRows[i].UniqueMapTag)),
                RequiresSpecificItem = requiresSpecific,
                IsNightmareMap = isNightmare,
                HasBonusObjective = isNormalBonus,
                IsWitnessable = isWitnessable,
                Region = atlasRow.IntOrNull("Region") ?? -1,
                ConnectionRows = [.. atlasRow.Ints("Connections")],
            };
        })];
        var byArea = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var node in maps)
            foreach (string areaId in node.Areas)
                byArea.TryAdd(areaId, node);
        return (maps, onAtlas, byArea, voidstoneCorners);
    }
}

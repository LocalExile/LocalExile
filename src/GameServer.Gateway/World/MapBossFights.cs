using System.Text.Json;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Device-recipe fights the area does not play by itself (21-hideouts.md §5). Maven invitations spawn
/// <c>MavenFights.WitnessAreas</c> bosses in MavenHub (or that many Atlas map bosses for The Atlas). A recipe arena
/// with a held-back last WorldAreas boss (Maven's Nucleus, Sirus after the throne, Atziri after her vessels) forms him
/// when the others are dead; Sirus also brings his storm objects. <c>AtlasVoidstoneSlots</c> drop the matching
/// Voidstone the first time those bosses are beaten and set the GrantAtlasUpgrade quest flags.
/// </summary>
public sealed class MapBossFights
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        Loaded = Load("data");
    }

    public const string StormVariety = "Metadata/Monsters/InvisibleFire/InvisibleFireOrionDeathZoneSupporter";
    public const int StormCount = 4;
    public const string WalkingSirus = "Metadata/Monsters/AtlasExiles/AtlasExile5";

    const string StonesKey = "voidstones", PartsKey = "voidstone_parts";

    /// <summary>Account+league shared backing store for <c>AtlasUpgrades1</c> (row 39, disjoint IDs from <c>0x72000000</c>).</summary>
    public static readonly AccountSharedRow SharedVoidstones = new("atlas.voidstones.v1", 0x72000000u);

    static readonly ConditionalWeakTable<AccountStash, StrongBox<int>> CachedMasks = new();

    public sealed record Invitation(int Slot, string Id, int ItemRow, int Count, IReadOnlyList<string> Bosses)
    {
        public int AreaLevel { get; init; } = 73;
        public int MinMapTier { get; init; }
        public int CompleteLeagueFlag { get; init; }
        public int PrereqLeagueFlag { get; init; }
        public int ReadyLeagueFlag { get; init; }
        public bool IsVoid { get; init; }
        public IReadOnlyList<ushort> WitnessAreaHashes { get; init; } = [];
    }

    public sealed record Phase(string AreaId, IReadOnlyList<string> First, string Last);

    public sealed record Stone(int Slot, string ItemId, string Flag, IReadOnlyList<string> Defeat,
        IReadOnlyList<string>? AllOf = null);

    // Recipe arenas whose last WorldAreas boss waits for the rest (not Uber Elder: both stand together).
    static readonly HashSet<string> PhasedAreas = new(StringComparer.Ordinal)
    {
        "MavenBoss", "AtlasExilesBoss5", "MapAtziri1", "MapAtziri2",
    };

    static MapBossFights Loaded = default!;

    readonly Dictionary<int, Invitation> _invites;
    readonly Dictionary<string, Phase> _phases;
    readonly IReadOnlyList<Stone> _stones;
    readonly IReadOnlyList<string> _atlasBosses;
    readonly string[][] _flagsByMask;

    MapBossFights(Dictionary<int, Invitation> invites, Dictionary<string, Phase> phases, IReadOnlyList<Stone> stones,
        IReadOnlyList<string> atlasBosses)
    {
        _invites = invites;
        _phases = phases;
        _stones = stones;
        _atlasBosses = atlasBosses;
        _flagsByMask = BuildFlagsByMask(stones);
    }

    static string[][] BuildFlagsByMask(IReadOnlyList<Stone> stones)
    {
        var table = new string[16][];
        for (int mask = 0; mask < 16; mask++)
        {
            var flags = new List<string>(4);
            for (int i = 0; i < stones.Count; i++)
            {
                var stone = stones[i];
                if (stone.Slot is >= 0 and < 4 && (mask & (1 << stone.Slot)) != 0 && stone.Flag.Length > 0)
                    flags.Add(stone.Flag);
            }
            table[mask] = flags.Count == 0 ? [] : flags.ToArray();
        }
        return table;
    }

    /// <summary>Zero-allocation lookup of transient Voidstone quest flags for a 4-bit slot mask (0..15).</summary>
    public string[] AreaQuestFlagsForMask(int mask) => _flagsByMask[mask & 0xF];

    public static MapBossFights Current => Loaded;

    public IReadOnlyList<string> AtlasBosses => _atlasBosses;

    /// <summary>All loaded MavenFights invitation rows in slot order (0..10).</summary>
    public IReadOnlyList<Invitation> Invitations => [.. _invites.Values.OrderBy(i => i.Slot)];

    /// <summary>When true, MavenHub boss spawning is deferred to the central Crucible activation device instead of
    /// spawning automatically on area entry.</summary>
    public bool DeferMavenHubSpawn { get; set; }

    public Invitation? InvitationOf(int itemRow) => _invites.GetValueOrDefault(itemRow);

    public Invitation? InvitationById(string id) =>
        _invites.Values.FirstOrDefault(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public Invitation? InvitationBySlot(int slot) =>
        _invites.Values.FirstOrDefault(i => i.Slot == slot);

    /// <summary>The bosses a Maven invitation stands in MavenHub: WitnessAreas' last WorldAreas boss, or that many
    /// ordinary Atlas map bosses when the row has none (The Atlas). Returns empty when <see cref="DeferMavenHubSpawn"/>
    /// is enabled so the Maven Crucible device controls the encounter start.</summary>
    public IReadOnlyList<string> Witnesses(int itemRow) =>
        DeferMavenHubSpawn ? [] : CrucibleWitnesses(itemRow);

    /// <summary>Fallback bosses for a Maven Crucible invitation when invoked by the Crucible device.</summary>
    public IReadOnlyList<string> CrucibleWitnesses(int itemRow)
    {
        if (InvitationOf(itemRow) is not { } fight) return [];
        if (fight.Bosses.Count > 0) return fight.Bosses;
        return [.. _atlasBosses.Distinct(StringComparer.Ordinal).Take(Math.Max(1, fight.Count))];
    }

    public Phase? PhaseOf(string areaId) => _phases.GetValueOrDefault(areaId);

    /// <summary>Marks the held-back last boss absent so Plan does not place him with the first wave.</summary>
    public PackCatalog.AreaPacks HoldFinal(PackCatalog.AreaPacks area, Func<int, string?> varietyId)
    {
        if (PhaseOf(area.AreaId) is not { } phase) return area;
        var absent = new HashSet<int>(area.Absent);
        for (int i = 0; i < area.Bosses.Count; i++)
            if (varietyId(area.Bosses[i]) == phase.Last) absent.Add(i);
        return absent.Count == area.Absent.Count ? area : area with { Absent = absent };
    }

    /// <summary>The last boss, once this death was one of the first wave and none of them is left alive.</summary>
    public string? FormsAfter(string areaId, string varietyId, Func<string, bool> firstWaveAlive)
    {
        if (PhaseOf(areaId) is not { } phase || !phase.First.Contains(varietyId)) return null;
        return phase.First.Any(firstWaveAlive) ? null : phase.Last;
    }

    public static bool StormsWith(string formed) => formed == WalkingSirus;

    /// <summary>Which Voidstone this kill unlocks (and an AllOf part to remember), given the slots and parts already saved.</summary>
    public (Stone? Ready, string? Part) Resolve(string varietyId, IReadOnlySet<int> haveSlots, IReadOnlySet<string> haveParts)
    {
        foreach (var stone in _stones)
        {
            if (haveSlots.Contains(stone.Slot)) continue;
            if (stone.Defeat.Contains(varietyId)) return (stone, null);
            if (stone.AllOf is { Count: > 0 } need && need.Contains(varietyId))
            {
                var next = haveParts.Append(varietyId).ToHashSet(StringComparer.Ordinal);
                return need.All(next.Contains) ? (stone, varietyId) : (null, varietyId);
            }
        }
        return default;
    }

    public static IReadOnlySet<int> Socketed(string? character) =>
        ParseSlots(character is null ? null : CharacterSaves.ModuleData(character, StonesKey));

    /// <summary>Account+league shared socketed Voidstone slot set (auto-migrating any legacy per-character unlock flags).</summary>
    public static IReadOnlySet<int> Socketed(AccountStash stash, string? legacyCharacter = null)
    {
        EnsureUnlockStateMigrated(stash, legacyCharacter);
        return ParseSlots(stash.ModuleData(StonesKey));
    }

    public Stone? StoneByItem(string itemId) =>
        _stones.FirstOrDefault(s => s.ItemId.Equals(itemId, StringComparison.Ordinal));

    /// <summary>All loaded Voidstone definitions (for transient quest flag sync across alts).</summary>
    public IReadOnlyList<Stone> Stones => _stones;

    /// <summary>Sockets or unsockets a Voidstone slot from the Atlas click (C→S 0xf6). False when the slot already
    /// matches <paramref name="on"/>.</summary>
    public bool SetSocketed(string character, int slot, bool on)
    {
        var have = Socketed(character).ToHashSet();
        if (!(on ? have.Add(slot) : have.Remove(slot))) return false;
        CharacterSaves.ChangeModuleData(character, StonesKey, _ => string.Join(',', have.Order()));
        return true;
    }

    /// <summary>Account+league shared <see cref="SetSocketed(string, int, bool)"/>.</summary>
    public bool SetSocketed(AccountStash stash, int slot, bool on, string? legacyCharacter = null)
    {
        EnsureUnlockStateMigrated(stash, legacyCharacter);
        bool changed = false;
        stash.ChangeModuleData(StonesKey, current =>
        {
            var have = ParseSlots(current);
            changed = on ? have.Add(slot) : have.Remove(slot);
            return changed ? string.Join(',', have.Order()) : null;
        });
        return changed;
    }

    /// <summary>Remembers a Voidstone part or sockets the slot. Returns the stone when it is newly unlocked.</summary>
    public Stone? Unlock(string character, string varietyId)
    {
        // Every kill asks: only a monster some Voidstone names needs the character's save looked at.
        if (!_stones.Any(s => s.Defeat.Contains(varietyId) || s.AllOf?.Contains(varietyId) == true)) return null;
        var have = Socketed(character);
        var parts = ParseParts(CharacterSaves.ModuleData(character, PartsKey));
        var (ready, part) = Resolve(varietyId, have, parts);
        if (part is not null && !parts.Contains(part))
            CharacterSaves.ChangeModuleData(character, PartsKey, _ => string.Join(',', parts.Append(part).Order(StringComparer.Ordinal)));
        if (ready is null || have.Contains(ready.Slot)) return null;
        CharacterSaves.ChangeModuleData(character, StonesKey, _ =>
            string.Join(',', have.Append(ready.Slot).Order()));
        return ready;
    }

    /// <summary>Account+league shared <see cref="Unlock(string, string)"/>.</summary>
    public Stone? Unlock(AccountStash stash, string varietyId, string? legacyCharacter = null)
    {
        if (!_stones.Any(s => s.Defeat.Contains(varietyId) || s.AllOf?.Contains(varietyId) == true)) return null;
        EnsureUnlockStateMigrated(stash, legacyCharacter);
        Stone? unlocked = null;
        Saves.Atomically(() =>
        {
            var have = ParseSlots(stash.ModuleData(StonesKey));
            var parts = ParseParts(stash.ModuleData(PartsKey));
            var (ready, part) = Resolve(varietyId, have, parts);
            if (part is not null)
            {
                stash.ChangeModuleData(PartsKey, current =>
                {
                    var latest = ParseParts(current);
                    return latest.Add(part) ? string.Join(',', latest.Order(StringComparer.Ordinal)) : null;
                });
            }
            if (ready is not null)
            {
                stash.ChangeModuleData(StonesKey, current =>
                {
                    var latest = ParseSlots(current);
                    if (!latest.Add(ready.Slot)) return null;
                    unlocked = ready;
                    return string.Join(',', latest.Order());
                });
            }
        });
        return unlocked;
    }

    static void EnsureUnlockStateMigrated(AccountStash stash, string? legacyCharacter)
    {
        if (string.IsNullOrEmpty(legacyCharacter)) return;
        string? peekStones = CharacterSaves.ModuleData(legacyCharacter, StonesKey);
        string? peekParts = CharacterSaves.ModuleData(legacyCharacter, PartsKey);
        if (string.IsNullOrWhiteSpace(peekStones) && string.IsNullOrWhiteSpace(peekParts)) return;
        Saves.Atomically(() =>
        {
            string? legacyStones = CharacterSaves.ModuleData(legacyCharacter, StonesKey);
            string? legacyParts = CharacterSaves.ModuleData(legacyCharacter, PartsKey);
            if (!string.IsNullOrWhiteSpace(legacyStones))
            {
                var fromChar = ParseSlots(legacyStones);
                if (fromChar.Count > 0)
                {
                    stash.ChangeModuleData(StonesKey, current =>
                    {
                        var merged = ParseSlots(current);
                        int before = merged.Count;
                        merged.UnionWith(fromChar);
                        return merged.Count == before && !string.IsNullOrEmpty(current) ? null : string.Join(',', merged.Order());
                    });
                }
                CharacterSaves.ChangeModuleData(legacyCharacter, StonesKey, _ => "");
            }
            if (!string.IsNullOrWhiteSpace(legacyParts))
            {
                var fromChar = ParseParts(legacyParts);
                if (fromChar.Count > 0)
                {
                    stash.ChangeModuleData(PartsKey, current =>
                    {
                        var merged = ParseParts(current);
                        int before = merged.Count;
                        merged.UnionWith(fromChar);
                        return merged.Count == before && !string.IsNullOrEmpty(current) ? null : string.Join(',', merged.Order(StringComparer.Ordinal));
                    });
                }
                CharacterSaves.ChangeModuleData(legacyCharacter, PartsKey, _ => "");
            }
        });
    }

    /// <summary>Computes the 4-bit Voidstone slot mask (bits 0..3) from <paramref name="items"/>.</summary>
    public static int ComputeVoidstoneMask(IReadOnlyList<InventoryItem> items, ItemCatalog catalog)
    {
        int mask = 0;
        var fights = Loaded;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            int slot = fights is not null && catalog.ByHash(it.Item.TypeHash) is { } type
                && fights.StoneByItem(type.Id) is { } stone
                ? stone.Slot
                : it.X;
            if (slot is >= 0 and < 4) mask |= 1 << slot;
        }
        return mask;
    }

    /// <summary>Updates the lock-free cached 4-bit Voidstone slot mask for <paramref name="stash"/>.</summary>
    public static void UpdateCachedVoidstoneMask(AccountStash stash, IReadOnlyList<InventoryItem> items, ItemCatalog catalog)
    {
        int mask = ComputeVoidstoneMask(items, catalog);
        if (CachedMasks.TryGetValue(stash, out var box))
            Volatile.Write(ref box.Value, mask);
        else
            CachedMasks.AddOrUpdate(stash, new StrongBox<int>(mask));
    }

    /// <summary>Returns the cached 4-bit Voidstone slot mask (0..15) for <paramref name="stash"/> with zero locks/allocations on cache hit.</summary>
    public static int CachedVoidstoneMask(AccountStash stash, ItemCatalog catalog)
    {
        if (CachedMasks.TryGetValue(stash, out var box))
            return Volatile.Read(ref box.Value);
        int mask = ComputeVoidstoneMask(SharedVoidstones.Items(stash, catalog), catalog);
        CachedMasks.AddOrUpdate(stash, new StrongBox<int>(mask));
        return mask;
    }

    /// <summary>Migrates any legacy per-character Voidstones in <see cref="PlayerInventories.AtlasUpgrades"/> and legacy
    /// unlock keys into <see cref="SharedVoidstones"/> / <paramref name="stash"/>. Redundant legacy Voidstones targeting
    /// an already-occupied shared slot are removed from legacy row 39 so they cannot ghost or duplicate.</summary>
    public static bool EnsureVoidstonesMigrated(
        PlayerInventories legacy,
        AccountStash stash,
        ItemCatalog catalog,
        string? legacyCharacter = null)
    {
        EnsureUnlockStateMigrated(stash, legacyCharacter);
        if (legacy.Items(PlayerInventories.AtlasUpgrades).Count == 0)
        {
            if (!CachedMasks.TryGetValue(stash, out _))
                UpdateCachedVoidstoneMask(stash, SharedVoidstones.Items(stash, catalog), catalog);
            return false;
        }
        bool migrated = false;
        Saves.Atomically(() =>
        {
            HashSet<int>? migratedSlots = null;
            SharedVoidstones.Mutate(stash, catalog, (shared, nextId) =>
            {
                var pending = legacy.Items(PlayerInventories.AtlasUpgrades);
                if (pending.Count == 0) return (false, false);
                var copy = new List<InventoryItem>(pending);
                bool sharedChanged = false;
                for (int i = 0; i < copy.Count; i++)
                {
                    var old = copy[i];
                    var stone = catalog.ByHash(old.Item.TypeHash) is { } type ? Loaded?.StoneByItem(type.Id) : null;
                    byte slotX = (byte)(stone?.Slot ?? old.X);
                    if (slotX > 3) continue;
                    bool occupied = false;
                    for (int j = 0; j < shared.Count; j++)
                    {
                        if (shared[j].X == slotX) { occupied = true; break; }
                    }
                    if (legacy.Remove(PlayerInventories.AtlasUpgrades, old.Id) is not { } taken) continue;
                    if (occupied) continue;
                    shared.Add(new InventoryItem(nextId(), slotX, 0, taken.Item));
                    (migratedSlots ??= []).Add(slotX);
                    sharedChanged = true;
                    migrated = true;
                }
                return (sharedChanged, sharedChanged);
            });
            if (migratedSlots is { Count: > 0 })
            {
                stash.ChangeModuleData(StonesKey, current =>
                {
                    var merged = ParseSlots(current);
                    int before = merged.Count;
                    merged.UnionWith(migratedSlots);
                    return merged.Count == before && !string.IsNullOrEmpty(current) ? null : string.Join(',', merged.Order());
                });
            }
        });
        UpdateCachedVoidstoneMask(stash, SharedVoidstones.Items(stash, catalog), catalog);
        return migrated;
    }

    /// <summary>Returns the current account+league shared Voidstone items in <c>AtlasUpgrades1</c> (row 39).</summary>
    public static IReadOnlyList<InventoryItem> VoidstoneItems(
        PlayerInventories legacy,
        AccountStash stash,
        ItemCatalog catalog,
        string? legacyCharacter = null)
    {
        EnsureVoidstonesMigrated(legacy, stash, catalog, legacyCharacter);
        return SharedVoidstones.Items(stash, catalog);
    }

    public static MapBossFights Load(string folder)
    {
        var varieties = VarietyIds(folder);
        var areaBosses = AreaBosses(folder, varieties);
        var areaHashes = AreaHashes(folder);
        var invites = new Dictionary<int, Invitation>();
        if (ClientTables.Has("MavenFights"))
        {
            int slotIndex = 0;
            foreach (var row in ClientTables.Table("MavenFights"))
            {
                int slot = slotIndex++;
                if (row.IntOrNull("BaseItemType") is not int item) continue;
                int[] areas = [.. row.Ints("WitnessAreas")];
                int count = (row.IntOrNull("WitnessesRequired") ?? areas.Length);
                invites[item] = new Invitation(slot, row.Text("Id") ?? "", item, count,
                    [.. areas.Select(a => areaBosses.GetValueOrDefault(a, "")).Where(id => id.Length > 0)])
                {
                    AreaLevel = row.IntOrNull("AreaLevel") ?? 73,
                    MinMapTier = row.IntOrNull("MinMapTier") ?? 0,
                    CompleteLeagueFlag = row.IntOrNull("__col3") ?? 0,
                    PrereqLeagueFlag = row.IntOrNull("__col6") ?? 0,
                    ReadyLeagueFlag = row.IntOrNull("__col9") ?? 0,
                    IsVoid = (row.IntOrNull("__col12") ?? 0) != 0 || areas.Length > 0,
                    WitnessAreaHashes = [.. areas.Select(a => areaHashes.GetValueOrDefault(a, (ushort)0)).Where(h => h != 0)],
                };
            }
        }

        var phases = new Dictionary<string, Phase>(StringComparer.Ordinal);
        foreach (var (areaId, bosses) in AllAreaBossLists(folder, varieties))
        {
            if (!PhasedAreas.Contains(areaId) || bosses.Count < 2) continue;
            string last = bosses[^1];
            var first = bosses.Where(id => id != last).Distinct(StringComparer.Ordinal).ToList();
            if (first.Count == 0 || last.Length == 0) continue;
            phases[areaId] = new(areaId, first, last);
        }

        var flags = FlagIds(folder);
        var items = ItemIds(folder);
        var stones = new List<Stone>();
        if (ClientTables.Has("AtlasVoidstoneSlots"))
        {
            var doc = ClientTables.Table("AtlasVoidstoneSlots");
            int i = 0;
            foreach (var row in doc)
            {
                int slot = (row.IntOrNull("SlotNumber") ?? i);
                i++;
                string itemId = items.GetValueOrDefault((row.IntOrNull("Voidstone") ?? -1), "");
                string flag = flags.GetValueOrDefault((row.IntOrNull("QuestFlag") ?? -1), "");
                if (itemId.Length == 0) continue;
                stones.Add(StoneOf(slot, itemId, flag));
            }
        }

        return new MapBossFights(invites, phases, stones, AtlasMapBosses(folder, varieties));
    }

    static Stone StoneOf(int slot, string itemId, string flag) => slot switch
    {
        // The Ceremonial Voidstone is earned by finishing the final Maven bar, not by the Nucleus' earlier
        // collapse/death (the fight's loot pool is keyed to the Nucleus; credit follows the Maven body).
        0 => new(slot, itemId, flag,
            ["Metadata/Monsters/MavenBoss/TheMaven", "Metadata/Monsters/MavenBoss/TheMavenEnraged_",
                "Metadata/Monsters/MavenBoss/TheMavenEnragedGauntlet"]),
        1 => new(slot, itemId, flag, ["Metadata/Monsters/AtlasBosses/TheShaperBossUberElder"],
            ["Metadata/Monsters/AtlasBosses/TheShaperBoss", "Metadata/Monsters/AtlasBosses/TheElder/TheElder"]),
        2 => new(slot, itemId, flag, [],
            ["Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss",
                "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss"]),
        3 => new(slot, itemId, flag,
            ["Metadata/Monsters/AtlasMemory/BenevolenceBoss", "Metadata/Monsters/AtlasMemory/BenevolenceBossUBER"]),
        _ => new(slot, itemId, flag, []),
    };

    static Dictionary<int, string> VarietyIds(string folder)
    {
        var map = new Dictionary<int, string>();
        if (!ClientTables.Has("MonsterVarieties")) return map;
        var doc = ClientTables.Table("MonsterVarieties");
        int row = 0;
        foreach (var v in doc)
            map[row++] = v.Text("Id") ?? "";
        return map;
    }

    static Dictionary<int, string> AreaBosses(string folder, IReadOnlyDictionary<int, string> varieties)
    {
        var map = new Dictionary<int, string>();
        foreach (var (i, _, bosses) in AreaRows(folder, varieties))
            if (bosses.Count > 0) map[i] = bosses[^1];
        return map;
    }

    static Dictionary<int, ushort> AreaHashes(string folder)
    {
        var map = new Dictionary<int, ushort>();
        if (!ClientTables.Has("WorldAreas")) return map;
        int i = 0;
        foreach (var a in ClientTables.Table("WorldAreas"))
        {
            if (a.IntOrNull("HASH16") is int h and > 0) map[i] = (ushort)h;
            i++;
        }
        return map;
    }

    static List<(string Id, IReadOnlyList<string> Bosses)> AllAreaBossLists(string folder,
        IReadOnlyDictionary<int, string> varieties) =>
        [.. AreaRows(folder, varieties).Select(a => (a.Id, a.Bosses))];

    static List<(int Index, string Id, IReadOnlyList<string> Bosses)> AreaRows(string folder,
        IReadOnlyDictionary<int, string> varieties)
    {
        var list = new List<(int, string, IReadOnlyList<string>)>();
        if (!ClientTables.Has("WorldAreas")) return list;
        var doc = ClientTables.Table("WorldAreas");
        int i = 0;
        foreach (var a in doc)
        {
            string[] bosses = [.. a.Ints("Bosses_MonsterVarietiesKeys")
                .Select(b => varieties.GetValueOrDefault(b, ""))
                .Where(id => id.Length > 0)];
            list.Add((i++, a.Text("Id") ?? "", bosses));
        }
        return list;
    }

    static List<string> AtlasMapBosses(string folder, IReadOnlyDictionary<int, string> varieties)
    {
        var bosses = new List<string>();
        if (!ClientTables.Has("AtlasNode") || !ClientTables.Has("WorldAreas")) return bosses;
        var n = ClientTables.Table("AtlasNode");
        var a = ClientTables.Table("WorldAreas");
        int areaCount = a.Count;
        foreach (var row in n)
        {
            if (!row.Bool("IsNormalMap") || row.Bool("NotOnAtlas")
                || row.IntOrNull("Area1") is not int area
                || area is int i && (i < 0 || i >= areaCount)) continue;
            var keys = a[area].Ints("Bosses_MonsterVarietiesKeys");
            if (keys.Length == 0) continue;
            string id = varieties.GetValueOrDefault(keys[^1], "");
            if (id.Length > 0) bosses.Add(id);
        }
        return bosses;
    }

    static Dictionary<int, string> FlagIds(string folder)
    {
        var map = new Dictionary<int, string>();
        if (!ClientTables.Has("QuestFlags")) return map;
        var doc = ClientTables.Table("QuestFlags");
        int row = 0;
        foreach (var f in doc)
            map[row++] = f.Text("Id") ?? "";
        return map;
    }

    static Dictionary<int, string> ItemIds(string folder)
    {
        var map = new Dictionary<int, string>();
        if (!ClientTables.Has("BaseItemTypes")) return map;
        var doc = ClientTables.Table("BaseItemTypes");
        int row = 0;
        foreach (var t in doc)
            map[row++] = t.Text("Id") ?? "";
        return map;
    }

    static HashSet<int> ParseSlots(string? text) =>
        [.. (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out int n) ? n : -1)
            .Where(n => n >= 0)];

    static HashSet<string> ParseParts(string? text) =>
        [.. (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)];
}

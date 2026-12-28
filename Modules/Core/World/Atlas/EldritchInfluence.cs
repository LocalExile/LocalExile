using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>The two Eldritch Primordial Bosses from <c>AtlasPrimordialBosses</c>.</summary>
public enum PrimordialBoss : byte
{
    None = 0,
    Tangle = 1,        // Eater of Worlds (Boss=0, bossOption=2, area stat 0x2a03 = 1)
    CleansingFire = 2, // Searing Exarch (Boss=1, bossOption=3, area stat 0x2a03 = 2)
}

/// <summary>
/// Eldritch Influence (Eater of Worlds / Tangle &amp; Searing Exarch / Cleansing Fire):
/// influenced monster pack spawning (<c>MonsterPacks 2836..2851</c>), full story progression
/// (<c>AtlasPrimordialBossInfluence</c> T9–T16, quest invitations, Infinite Hunger / Black Star / Eater / Exarch
/// kills, Voidstone Slot 2 <c>LQF 708</c>), repeatable 28-map (50 HardMode) invitation track, and
/// <see cref="KiracProgress"/> synchronization with <see cref="AtlasProgress"/>.
/// </summary>
public static class EldritchInfluence
{
    // AtlasPrimordialBosses metadata (rows 0 = Tangle, 1 = CleansingFire).
    public sealed record BossConfig(
        PrimordialBoss Boss,
        int TableRow,
        string Id,
        byte BossOption,
        int UnlockLeagueFlag,
        int StoryCompleteLeagueFlag,
        int MiniBossInvitationRow,
        int BossInvitationRow,
        int PickUpKeyQuestFlagRow,
        int QuestMiniBossKeyItemRow,
        int QuestBossKeyItemRow,
        int AltarTagRow,
        int OppositeTagRow,
        int AltarMiscObjectRow,
        string AltarMetadataPath);

    // One row of AtlasPrimordialBossInfluence (18 rows: 9 per boss, Progress 0..8).
    public sealed record InfluenceStep(
        PrimordialBoss Boss,
        int Progress,
        int MinMapTier,
        int NextLeagueFlag,
        int RequiredLeagueFlag,
        int? QuestItemRow,
        int? DefeatBossQuestFlagRow);

    // Eldritch pack definition loaded from MonsterPacks + MonsterPackEntries. The original seven positional
    // members keep their constructor and Deconstruct signatures for compiled callers; the MonstersPackEntries split
    // and pack-boss fields are init properties.
    public sealed record EldritchPack(
        int Row,
        string Id,
        PrimordialBoss Boss,
        int MinCount,
        int MaxCount,
        IReadOnlyList<(int VarietyRow, int Weight)> Entries,
        IReadOnlyList<int> BossVarieties)
    {
        public int BossChance { get; init; }
        public int BossCount { get; init; }
        public IReadOnlyList<(int VarietyRow, int Count)> FixedEntries { get; init; } = [];
        public IReadOnlyList<(int VarietyRow, int Weight)> RandomEntries { get; init; } = Entries;
    }

    // Per-instance live Eldritch state (shared across all players in the map instance).
    public sealed class InstanceContext
    {
        public PrimordialBoss Boss { get; init; }
        public int MapTier { get; init; }
        public bool HardMode { get; init; }
        public InstanceState? Instance { get; init; }
        public readonly object Gate = new();
        internal readonly SemaphoreSlim Delivery = new(1, 1);
        public readonly ConcurrentDictionary<uint, int> EldritchMonsters = new(); // monsterId -> packIndex
        public readonly ConcurrentDictionary<int, int> PackRemaining = new();     // packIndex -> remaining alive
        internal readonly HashSet<int> PendingPackAdmissions = [];                  // pack indexes whose hold slot is open
        internal IReadOnlyList<EldritchPack> PackTypes = [];
        internal int LastPackIndex;
        internal byte MonsterLevel;
        public readonly Dictionary<uint, EldritchAltars.SpawnedAltar> Altars = new();
        public readonly List<EldritchAltars.RolledMod> PlayerUpsides = [];
        public readonly List<EldritchAltars.RolledMod> PlayerDownsides = [];
        public readonly List<EldritchAltars.RolledMod> MinionUpsides = [];
        public readonly List<EldritchAltars.RolledMod> MinionDownsides = [];
        public readonly List<EldritchAltars.RolledMod> BossUpsides = [];
        public readonly List<EldritchAltars.RolledMod> BossDownsides = [];
        public readonly Dictionary<uint, int> ActivePlayerStats = [];
        public readonly Dictionary<uint, int> ActivePlayerDropStats = [];
        public readonly Dictionary<uint, int> ActiveMinionCombatStats = [];
        public readonly Dictionary<uint, int> ActiveMinionDropStats = [];
        public readonly Dictionary<uint, int> ActiveBossCombatStats = [];
        public readonly Dictionary<uint, int> ActiveBossDropStats = [];
        // Immutable snapshots published under Gate on altar activation so hot paths (ApplyDrops) allocate nothing per kill.
        public volatile IReadOnlyDictionary<uint, int>? PlayerDropSnapshot;
        public volatile IReadOnlyDictionary<uint, int>? MinionDropSnapshot;
        public volatile IReadOnlyDictionary<uint, int>? BossDropSnapshot;
        internal uint? CompletingBossId;
        public int AltarsSpawned;
        public int AltarsActivated;
        public int EldritchKills;
        internal int FirstInfluenceAltarRolled;
        public bool MapBossDead;
        public bool StoryStepAdvanced;
        public bool TrackerStepAdvanced;
        public int TrackerDelta;
        public bool QuestInvitationDropped;
        public readonly HashSet<string> TrackerAdvancedPeers = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> DeferredMilestonePeers = new(StringComparer.OrdinalIgnoreCase);
    }

    // Quest / LeagueQuestFlag constants verified against client.db & act11-protocol-spec.md.
    public const int LqfTangleUnlocked = 351;
    public const int LqfCleansingFireUnlocked = 352;
    public const int LqfTangleMiniBossDefeated = 207;
    public const int LqfTangleBossDefeated = 212;
    public const int LqfTangleWatchstone = 221;
    public const int LqfCleansingFireMiniBossDefeated = 323;
    public const int LqfCleansingFireBossDefeated = 328;
    public const int LqfCleansingFireWatchstone = 222;
    public const int LqfEldritchVoidstoneSlot2 = 708; // PrimordialWatchstoneUnlockedExarchEater (requires BOTH 221 & 222)
    const int UnusedLeagueFlagSentinel = 1911;

    public const string TangleTrackerKey = "atlas.tangleProgress";
    public const string CleansingTrackerKey = "atlas.cleansingProgress";

    // Arena WorldAreas Ids & Boss MonsterVarieties Ids (verified in client.db).
    public const string TangleMiniBossArea = "MapWorldsPrimordialBoss1";        // Seething Chyme
    public const string CleansingMiniBossArea = "MapWorldsPrimordialBoss2";     // Polaric Void
    public const string CleansingBossArea = "MapWorldsPrimordialBoss3";         // Absence of Patience and Wisdom
    public const string TangleBossArea = "MapWorldsPrimordialBoss4";            // Absence of Symmetry and Harmony

    public const string InfiniteHungerVariety = "Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_";
    public const string BlackStarVariety = "Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss";
    public const string EaterOfWorldsVariety = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss";
    public const string SearingExarchVariety = "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss";

    // BaseItemTypes Ids for quest and tradeable invitations (4673..4680).
    public const string QuestWrithingInvitationId = "Metadata/Items/MapFragments/Primordial/QuestTangleKey";
    public const string TradeWrithingInvitationId = "Metadata/Items/MapFragments/Primordial/CurrencyTangleKey";
    public const string QuestScreamingInvitationId = "Metadata/Items/MapFragments/Primordial/QuestTangleBossKey";
    public const string TradeScreamingInvitationId = "Metadata/Items/MapFragments/Primordial/CurrencyTangleBossKey";
    public const string QuestPolaricInvitationId = "Metadata/Items/MapFragments/Primordial/QuestCleansingFireKey";
    public const string TradePolaricInvitationId = "Metadata/Items/MapFragments/Primordial/CurrencyCleansingFireKey";
    public const string QuestIncandescentInvitationId = "Metadata/Items/MapFragments/Primordial/QuestCleansingFireBossKey";
    public const string TradeIncandescentInvitationId = "Metadata/Items/MapFragments/Primordial/CurrencyCleansingFireBossKey";

    // QuestFlag names (verified in client.db).
    public const string QfTangleDefeatMapBoss = "TangleDefeatMapBoss";                // 1996
    public const string QfCleansingDefeatMapBoss = "CleansingFireDefeatMapBoss";      // 1997
    public const string QfPickUpTangleKey = "PickUpTangleKey";                        // 957
    public const string QfPickUpCleansingKey = "PickUpCleansingFireKey";              // 958
    public const string QfHaveTangleKey1 = "HaveTangleKey1";                          // 953
    public const string QfHaveTangleKey2 = "HaveTangleKey2";                          // 954
    public const string QfHaveCleansingKey1 = "HaveCleansingFireKey1";                // 955
    public const string QfHaveCleansingKey2 = "HaveCleansingFireKey2";                // 956
    public const string QfTanglePortalsOpen = "TanglePortalsOpen";                    // 986
    public const string QfCleansingPortalsOpen = "CleansingFirePortalsOpen";          // 987
    public const string QfInTangleArena = "InTangleArena";                            // 1900
    public const string QfInCleansingArena = "InCleansingFireArena";                  // 1901

    static readonly string[] TangleArenaFlags = [QfInTangleArena];
    static readonly string[] CleansingArenaFlags = [QfInCleansingArena];
    static readonly string[] TanglePortalFlags = [QfTanglePortalsOpen];
    static readonly string[] CleansingPortalFlags = [QfCleansingPortalsOpen];
    static readonly string[] TangleArenaAndPortalFlags = [QfInTangleArena, QfTanglePortalsOpen];
    static readonly string[] CleansingArenaAndPortalFlags = [QfInCleansingArena, QfCleansingPortalsOpen];
    static readonly string[] NoAreaFlags = [];

    static readonly ConditionalWeakTable<InstanceState, InstanceContext> Instances = new();

    const int MaxPackCenters = 64;
    const int MaxPackMembers = 64;
    const string StateKey = "Atlas.EldritchInfluence";
    static readonly JsonSerializerOptions StateJson = new() { IncludeFields = true };

    sealed class PackCountKeyComparer : IEqualityComparer<(PrimordialBoss Boss, string SetId)>
    {
        public static readonly PackCountKeyComparer Instance = new();
        public bool Equals((PrimordialBoss Boss, string SetId) x, (PrimordialBoss Boss, string SetId) y) =>
            x.Boss == y.Boss && string.Equals(x.SetId, y.SetId, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((PrimordialBoss Boss, string SetId) key) =>
            HashCode.Combine((int)key.Boss, StringComparer.OrdinalIgnoreCase.GetHashCode(key.SetId ?? ""));
    }

    static Dictionary<PrimordialBoss, BossConfig> _bosses = [];
    static Dictionary<PrimordialBoss, IReadOnlyList<InfluenceStep>> _steps = [];
    static Dictionary<PrimordialBoss, IReadOnlyList<EldritchPack>> _packs = [];
    static Dictionary<(PrimordialBoss Boss, string SetId), (int Min, int Max)> _packCountRanges = new(PackCountKeyComparer.Instance);
    static Dictionary<PrimordialBoss, HashSet<string>> _varietyIds = [];
    static Dictionary<int, string> _questFlagNames = [];
    static Dictionary<int, string> _baseItemIds = [];

    public static IReadOnlyDictionary<PrimordialBoss, BossConfig> Bosses => _bosses;
    public static IReadOnlyDictionary<PrimordialBoss, IReadOnlyList<InfluenceStep>> Steps => _steps;
    public static IReadOnlyDictionary<PrimordialBoss, IReadOnlyList<EldritchPack>> Packs => _packs;

    public static PrimordialBoss BossFromOption(byte bossOption) => bossOption switch
    {
        2 => PrimordialBoss.Tangle,
        3 => PrimordialBoss.CleansingFire,
        _ => PrimordialBoss.None,
    };

    public static PrimordialBoss BossFromAreaStat(int areaStatValue) => areaStatValue switch
    {
        1 => PrimordialBoss.Tangle,
        2 => PrimordialBoss.CleansingFire,
        _ => PrimordialBoss.None,
    };

    public static InstanceContext? ContextOf(Player player)
    {
        if (player.Instance is not { } inst) return null;
        if (Instances.TryGetValue(inst, out var ctx)) return ctx;
        lock (inst.ContentState)
        {
            if (Instances.TryGetValue(inst, out ctx)) return ctx;
            if (LoadContext(inst) is not { } loaded) return null;
            Instances.Add(inst, loaded);
            return loaded;
        }
    }

    public static InstanceContext GetOrCreateContext(Player player, PrimordialBoss boss, int mapTier)
    {
        var inst = player.Instance;
        lock (inst.ContentState)
        {
            if (Instances.TryGetValue(inst, out var ctx)) return ctx;
            if (LoadContext(inst) is { } loaded)
            {
                Instances.Add(inst, loaded);
                return loaded;
            }
            var created = new InstanceContext
            {
                Boss = boss,
                MapTier = mapTier,
                HardMode = LeagueFor(player).HardMode,
                Instance = inst,
            };
            Instances.Add(inst, created);
            Persist(created);
            return created;
        }
    }

    sealed class SavedStat
    {
        public uint Id;
        public int Value;
    }

    sealed class SavedRolledMod
    {
        public int ChoiceRow;
        public int ModRow;
        public int[] StatValues = [];
    }

    sealed class SavedOption
    {
        public int TargetType;
        public List<SavedRolledMod> Downsides = [];
        public List<SavedRolledMod> Upsides = [];
    }

    sealed class SavedAltar
    {
        public uint EntityId;
        public PrimordialBoss Boss;
        public string MetadataPath = "";
        public int X, Y;
        public bool Activated;
        public SavedOption Choice1 = new();
        public SavedOption Choice2 = new();
    }

    sealed class SavedPackMember
    {
        public uint Id;
        public int PackIndex;
    }

    sealed class SavedPackRemaining
    {
        public int PackIndex;
        public int Remaining;
    }

    sealed class EldritchStateDto
    {
        public PrimordialBoss Boss;
        public int MapTier;
        public bool HardMode;
        public List<SavedAltar> Altars = [];
        public List<SavedRolledMod> PlayerUpsides = [];
        public List<SavedRolledMod> PlayerDownsides = [];
        public List<SavedRolledMod> MinionUpsides = [];
        public List<SavedRolledMod> MinionDownsides = [];
        public List<SavedRolledMod> BossUpsides = [];
        public List<SavedRolledMod> BossDownsides = [];
        public List<SavedStat> ActivePlayerStats = [];
        public List<SavedStat> ActivePlayerDropStats = [];
        public List<SavedStat> ActiveMinionCombatStats = [];
        public List<SavedStat> ActiveMinionDropStats = [];
        public List<SavedStat> ActiveBossCombatStats = [];
        public List<SavedStat> ActiveBossDropStats = [];
        public List<SavedStat>? PlayerDropSnapshot;
        public List<SavedStat>? MinionDropSnapshot;
        public List<SavedStat>? BossDropSnapshot;
        public int AltarsSpawned;
        public int AltarsActivated;
        public int EldritchKills;
        public int LastPackIndex;
        public byte MonsterLevel;
        public List<int> PackTypeRows = [];
        public List<int> PendingPackAdmissions = [];
        public bool MapBossDead;
        public bool StoryStepAdvanced;
        public bool TrackerStepAdvanced;
        public int TrackerDelta;
        public bool QuestInvitationDropped;
        public List<string> TrackerAdvancedPeers = [];
        public List<string> DeferredMilestonePeers = [];
        public List<SavedPackMember> EldritchMonsters = [];
        public List<SavedPackRemaining> PackRemaining = [];
        public bool HasCompletingBoss;
        public uint CompletingBossId;
        public int FirstInfluenceAltarRolled;
    }

    static List<SavedStat> SaveStats(IReadOnlyDictionary<uint, int> stats) =>
        [.. stats.Select(kv => new SavedStat { Id = kv.Key, Value = kv.Value })];

    static List<SavedStat>? SaveSnapshot(IReadOnlyDictionary<uint, int>? stats) =>
        stats is null ? null : SaveStats(stats);

    static List<SavedRolledMod> SaveMods(IReadOnlyList<EldritchAltars.RolledMod> mods) =>
        [.. mods.Select(m => new SavedRolledMod
        {
            ChoiceRow = m.Def.ChoiceRow,
            ModRow = m.Def.ModRow,
            StatValues = [.. m.StatValues],
        })];

    static Dictionary<uint, int> RestoreStats(IReadOnlyList<SavedStat> stats)
    {
        var result = new Dictionary<uint, int>();
        foreach (var stat in stats) result[stat.Id] = stat.Value;
        return result;
    }

    static Dictionary<uint, int>? RestoreSnapshot(IReadOnlyList<SavedStat>? stats) =>
        stats is null ? null : RestoreStats(stats);

    static List<EldritchAltars.RolledMod> RestoreMods(IReadOnlyList<SavedRolledMod> mods)
    {
        var result = new List<EldritchAltars.RolledMod>(mods.Count);
        foreach (var saved in mods)
        {
            if (EldritchAltars.FindChoice(saved.ChoiceRow, saved.ModRow) is not { } def) continue;
            int[] values = saved.StatValues ?? [];
            if (values.Length != def.Stats.Count) Array.Resize(ref values, def.Stats.Count);
            result.Add(new(def, values));
        }
        return result;
    }

    static EldritchAltars.AltarOption RestoreOption(SavedOption saved) =>
        new(saved.TargetType, RestoreMods(saved.Downsides), RestoreMods(saved.Upsides));

    static EldritchStateDto Capture(InstanceContext ctx) => new()
    {
        Boss = ctx.Boss,
        MapTier = ctx.MapTier,
        HardMode = ctx.HardMode,
        Altars = [.. ctx.Altars.Values.Select(a => new SavedAltar
        {
            EntityId = a.EntityId,
            Boss = a.Boss,
            MetadataPath = a.MetadataPath,
            X = a.X,
            Y = a.Y,
            Activated = a.Activated,
            Choice1 = new SavedOption
            {
                TargetType = a.Choice1.TargetType,
                Downsides = SaveMods(a.Choice1.Downsides),
                Upsides = SaveMods(a.Choice1.Upsides),
            },
            Choice2 = new SavedOption
            {
                TargetType = a.Choice2.TargetType,
                Downsides = SaveMods(a.Choice2.Downsides),
                Upsides = SaveMods(a.Choice2.Upsides),
            },
        })],
        PlayerUpsides = SaveMods(ctx.PlayerUpsides),
        PlayerDownsides = SaveMods(ctx.PlayerDownsides),
        MinionUpsides = SaveMods(ctx.MinionUpsides),
        MinionDownsides = SaveMods(ctx.MinionDownsides),
        BossUpsides = SaveMods(ctx.BossUpsides),
        BossDownsides = SaveMods(ctx.BossDownsides),
        ActivePlayerStats = SaveStats(ctx.ActivePlayerStats),
        ActivePlayerDropStats = SaveStats(ctx.ActivePlayerDropStats),
        ActiveMinionCombatStats = SaveStats(ctx.ActiveMinionCombatStats),
        ActiveMinionDropStats = SaveStats(ctx.ActiveMinionDropStats),
        ActiveBossCombatStats = SaveStats(ctx.ActiveBossCombatStats),
        ActiveBossDropStats = SaveStats(ctx.ActiveBossDropStats),
        PlayerDropSnapshot = SaveSnapshot(ctx.PlayerDropSnapshot),
        MinionDropSnapshot = SaveSnapshot(ctx.MinionDropSnapshot),
        BossDropSnapshot = SaveSnapshot(ctx.BossDropSnapshot),
        AltarsSpawned = ctx.AltarsSpawned,
        AltarsActivated = ctx.AltarsActivated,
        EldritchKills = ctx.EldritchKills,
        LastPackIndex = ctx.LastPackIndex,
        MonsterLevel = ctx.MonsterLevel,
        PackTypeRows = [.. ctx.PackTypes.Select(p => p.Row)],
        PendingPackAdmissions = [.. ctx.PendingPackAdmissions],
        MapBossDead = ctx.MapBossDead,
        StoryStepAdvanced = ctx.StoryStepAdvanced,
        TrackerStepAdvanced = ctx.TrackerStepAdvanced,
        TrackerDelta = ctx.TrackerDelta,
        QuestInvitationDropped = ctx.QuestInvitationDropped,
        TrackerAdvancedPeers = [.. ctx.TrackerAdvancedPeers],
        DeferredMilestonePeers = [.. ctx.DeferredMilestonePeers],
        EldritchMonsters = [.. ctx.EldritchMonsters.Select(kv => new SavedPackMember { Id = kv.Key, PackIndex = kv.Value })],
        PackRemaining = [.. ctx.PackRemaining.Select(kv => new SavedPackRemaining { PackIndex = kv.Key, Remaining = kv.Value })],
        HasCompletingBoss = ctx.CompletingBossId.HasValue,
        CompletingBossId = ctx.CompletingBossId ?? 0,
        FirstInfluenceAltarRolled = ctx.FirstInfluenceAltarRolled,
    };

    static InstanceContext? LoadContext(InstanceState instance)
    {
        if (!instance.ContentState.TryGetValue(StateKey, out string? json)) return null;
        EldritchStateDto? saved;
        try { saved = JsonSerializer.Deserialize<EldritchStateDto>(json, StateJson); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            Console.WriteLine($"[atlas] Eldritch instance state could not be read: {ex.Message}");
            return null;
        }
        if (saved is null) return null;
        var ctx = new InstanceContext
        {
            Boss = saved.Boss,
            MapTier = saved.MapTier,
            HardMode = saved.HardMode,
            Instance = instance,
            AltarsSpawned = saved.AltarsSpawned,
            AltarsActivated = saved.AltarsActivated,
            EldritchKills = saved.EldritchKills,
            LastPackIndex = saved.LastPackIndex,
            MonsterLevel = saved.MonsterLevel,
            MapBossDead = saved.MapBossDead,
            StoryStepAdvanced = saved.StoryStepAdvanced,
            TrackerStepAdvanced = saved.TrackerStepAdvanced,
            TrackerDelta = saved.TrackerDelta,
            QuestInvitationDropped = saved.QuestInvitationDropped,
            CompletingBossId = saved.HasCompletingBoss ? saved.CompletingBossId : null,
            FirstInfluenceAltarRolled = saved.FirstInfluenceAltarRolled,
        };
        foreach (var savedAltar in saved.Altars)
            ctx.Altars[savedAltar.EntityId] = new EldritchAltars.SpawnedAltar
            {
                EntityId = savedAltar.EntityId,
                Boss = savedAltar.Boss,
                MetadataPath = savedAltar.MetadataPath,
                X = savedAltar.X,
                Y = savedAltar.Y,
                Choice1 = RestoreOption(savedAltar.Choice1),
                Choice2 = RestoreOption(savedAltar.Choice2),
                Activated = savedAltar.Activated,
            };
        ctx.PlayerUpsides.AddRange(RestoreMods(saved.PlayerUpsides));
        ctx.PlayerDownsides.AddRange(RestoreMods(saved.PlayerDownsides));
        ctx.MinionUpsides.AddRange(RestoreMods(saved.MinionUpsides));
        ctx.MinionDownsides.AddRange(RestoreMods(saved.MinionDownsides));
        ctx.BossUpsides.AddRange(RestoreMods(saved.BossUpsides));
        ctx.BossDownsides.AddRange(RestoreMods(saved.BossDownsides));
        foreach (var (key, value) in RestoreStats(saved.ActivePlayerStats)) ctx.ActivePlayerStats[key] = value;
        foreach (var (key, value) in RestoreStats(saved.ActivePlayerDropStats)) ctx.ActivePlayerDropStats[key] = value;
        foreach (var (key, value) in RestoreStats(saved.ActiveMinionCombatStats)) ctx.ActiveMinionCombatStats[key] = value;
        foreach (var (key, value) in RestoreStats(saved.ActiveMinionDropStats)) ctx.ActiveMinionDropStats[key] = value;
        foreach (var (key, value) in RestoreStats(saved.ActiveBossCombatStats)) ctx.ActiveBossCombatStats[key] = value;
        foreach (var (key, value) in RestoreStats(saved.ActiveBossDropStats)) ctx.ActiveBossDropStats[key] = value;
        ctx.PlayerDropSnapshot = RestoreSnapshot(saved.PlayerDropSnapshot);
        ctx.MinionDropSnapshot = RestoreSnapshot(saved.MinionDropSnapshot);
        ctx.BossDropSnapshot = RestoreSnapshot(saved.BossDropSnapshot);
        foreach (string peer in saved.TrackerAdvancedPeers) ctx.TrackerAdvancedPeers.Add(peer);
        foreach (string peer in saved.DeferredMilestonePeers) ctx.DeferredMilestonePeers.Add(peer);
        foreach (var member in saved.EldritchMonsters) ctx.EldritchMonsters[member.Id] = member.PackIndex;
        foreach (var item in saved.PackRemaining) ctx.PackRemaining[item.PackIndex] = item.Remaining;
        foreach (int packIndex in saved.PendingPackAdmissions)
        {
            int remaining = ctx.PackRemaining.TryGetValue(packIndex, out int count) ? count - 1 : 0;
            if (remaining > 0) ctx.PackRemaining[packIndex] = remaining;
            else ctx.PackRemaining.TryRemove(packIndex, out _);
        }
        if (_packs.TryGetValue(ctx.Boss, out var bossPacks))
        {
            var byRow = bossPacks.ToDictionary(p => p.Row);
            var restored = new List<EldritchPack>();
            foreach (int row in saved.PackTypeRows)
                if (byRow.TryGetValue(row, out var pack)) restored.Add(pack);
            ctx.PackTypes = restored;
        }
        int maxPackIndex = 0;
        foreach (int packIndex in ctx.PackRemaining.Keys) if (packIndex > maxPackIndex) maxPackIndex = packIndex;
        foreach (int packIndex in ctx.EldritchMonsters.Values) if (packIndex > maxPackIndex) maxPackIndex = packIndex;
        if (ctx.LastPackIndex < maxPackIndex) ctx.LastPackIndex = maxPackIndex;
        // The game module keeps the additive altar loot bucket; re-publish it if the Atlas module reloaded.
        if (ctx.PlayerDropSnapshot is { } drops)
        {
            var loot = global::Game.LootStateOf(instance);
            loot.AltarExperiencePct = drops.GetValueOrDefault(Stat.MapExperienceGainPlusPct);
            loot.AltarIiqPct = drops.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct);
            loot.AltarIirPct = drops.GetValueOrDefault(Stat.MapItemDropRarityPlusPct);
        }
        return ctx;
    }

    /// <summary>Persists the encounter snapshot on the instance so an Atlas module reload keeps altars, active
    /// player stats, non-repeating downside exclusions and pack membership while a peer keeps the area alive.</summary>
    internal static void Persist(InstanceContext ctx)
    {
        if (ctx.Instance is not { } instance) return;
        lock (ctx.Gate)
        {
            try { instance.ContentState[StateKey] = JsonSerializer.Serialize(Capture(ctx), StateJson); }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                Console.WriteLine($"[atlas] Eldritch instance state could not be saved: {ex.Message}");
            }
        }
    }

    internal static void PersistAllActive()
    {
        foreach (var (_, ctx) in Instances) Persist(ctx);
    }

    public static bool IsEldritchMonster(InstanceContext ctx, uint objectId, string varietyId) =>
        (objectId != 0 && ctx.EldritchMonsters.ContainsKey(objectId))
        || (_varietyIds.TryGetValue(ctx.Boss, out var set) && set.Contains(varietyId));

    /// <summary>Loads <c>AtlasPrimordialBosses</c>, <c>AtlasPrimordialBossInfluence</c>, and Eldritch
    /// <c>MonsterPacks</c> / <c>MonsterPackEntries</c> from <c>client.db</c>.</summary>
    public static void LoadData()
    {
        var qfNames = new Dictionary<int, string>();
        if (ClientTables.Has("QuestFlags"))
        {
            int idx = 0;
            foreach (var r in ClientTables.Table("QuestFlags"))
                qfNames[idx++] = r.Text("Id") ?? "";
        }
        _questFlagNames = qfNames;

        var itemIds = new Dictionary<int, string>();
        if (ClientTables.Has("BaseItemTypes"))
        {
            int idx = 0;
            foreach (var r in ClientTables.Table("BaseItemTypes"))
                itemIds[idx++] = r.Text("Id") ?? "";
        }
        _baseItemIds = itemIds;

        var questItemItemRows = new Dictionary<int, int>();
        if (ClientTables.Has("QuestItems"))
        {
            int idx = 0;
            foreach (var r in ClientTables.Table("QuestItems"))
            {
                if (r.IntOrNull("Item") is int baseItemRow)
                    questItemItemRows[idx] = baseItemRow;
                idx++;
            }
        }

        var miscObjectPaths = new Dictionary<int, string>();
        if (ClientTables.Has("MiscObjects"))
        {
            int idx = 0;
            foreach (var r in ClientTables.Table("MiscObjects"))
                miscObjectPaths[idx++] = r.Has("EffectVirtualPath") ? r.Text("EffectVirtualPath") ?? "" : "";
        }

        var bosses = new Dictionary<PrimordialBoss, BossConfig>();
        if (ClientTables.Has("AtlasPrimordialBosses"))
        {
            int idx = 0;
            foreach (var r in ClientTables.Table("AtlasPrimordialBosses"))
            {
                int row = idx++;
                var boss = row switch
                {
                    0 => PrimordialBoss.Tangle,
                    1 => PrimordialBoss.CleansingFire,
                    _ => PrimordialBoss.None,
                };
                if (boss == PrimordialBoss.None) continue;
                int altarMiscRow = r.IntOrNull("Altar") ?? (boss == PrimordialBoss.Tangle ? 615 : 616);
                string altarPath = miscObjectPaths.GetValueOrDefault(altarMiscRow,
                    boss == PrimordialBoss.Tangle ? PrimordialAltarObject.TanglePath : PrimordialAltarObject.CleansingFirePath);
                if (altarPath.Length == 0)
                    altarPath = boss == PrimordialBoss.Tangle ? PrimordialAltarObject.TanglePath : PrimordialAltarObject.CleansingFirePath;
                int minorKeyQi = r.IntOrNull("MinorBossKey") ?? -1;
                int bossKeyQi = r.IntOrNull("BossQuestKey") ?? -1;
                bosses[boss] = new BossConfig(
                    Boss: boss,
                    TableRow: row,
                    Id: r.Text("Id") ?? boss.ToString(),
                    BossOption: (byte)(r.IntOrNull("__col1") ?? (boss == PrimordialBoss.Tangle ? 2 : 3)),
                    UnlockLeagueFlag: r.IntOrNull("__col2") ?? (boss == PrimordialBoss.Tangle ? LqfTangleUnlocked : LqfCleansingFireUnlocked),
                    StoryCompleteLeagueFlag: r.IntOrNull("__col3") ?? (boss == PrimordialBoss.Tangle ? LqfTangleBossDefeated : LqfCleansingFireBossDefeated),
                    MiniBossInvitationRow: r.IntOrNull("MiniBossInvitation") ?? (boss == PrimordialBoss.Tangle ? 4674 : 4678),
                    BossInvitationRow: r.IntOrNull("BossInvitation") ?? (boss == PrimordialBoss.Tangle ? 4676 : 4680),
                    PickUpKeyQuestFlagRow: r.IntOrNull("PickUpKey") ?? (boss == PrimordialBoss.Tangle ? 957 : 958),
                    QuestMiniBossKeyItemRow: questItemItemRows.GetValueOrDefault(minorKeyQi, boss == PrimordialBoss.Tangle ? 4673 : 4677),
                    QuestBossKeyItemRow: questItemItemRows.GetValueOrDefault(bossKeyQi, boss == PrimordialBoss.Tangle ? 4675 : 4679),
                    AltarTagRow: r.IntOrNull("Tag") ?? (boss == PrimordialBoss.Tangle ? 962 : 961),
                    OppositeTagRow: r.IntOrNull("OppositeTag") ?? (boss == PrimordialBoss.Tangle ? 961 : 962),
                    AltarMiscObjectRow: altarMiscRow,
                    AltarMetadataPath: altarPath);
            }
        }
        _bosses = bosses;

        var stepsByBoss = new Dictionary<PrimordialBoss, List<InfluenceStep>>
        {
            [PrimordialBoss.Tangle] = [],
            [PrimordialBoss.CleansingFire] = [],
        };
        if (ClientTables.Has("AtlasPrimordialBossInfluence"))
        {
            foreach (var r in ClientTables.Table("AtlasPrimordialBossInfluence"))
            {
                var boss = r.IntOrNull("Boss") switch
                {
                    0 => PrimordialBoss.Tangle,
                    1 => PrimordialBoss.CleansingFire,
                    _ => PrimordialBoss.None,
                };
                if (boss == PrimordialBoss.None) continue;
                int? qiRow = r.IntOrNull("QuestItem");
                int? itemRow = qiRow is int q && questItemItemRows.TryGetValue(q, out int br) ? br : null;
                stepsByBoss[boss].Add(new InfluenceStep(
                    Boss: boss,
                    Progress: r.IntOrNull("Progress") ?? 0,
                    MinMapTier: r.IntOrNull("MinMapTier") ?? 9,
                    NextLeagueFlag: r.IntOrNull("__col3") ?? UnusedLeagueFlagSentinel,
                    RequiredLeagueFlag: r.IntOrNull("__col4") ?? 0,
                    QuestItemRow: itemRow,
                    DefeatBossQuestFlagRow: r.IntOrNull("QuestFlag")));
            }
        }
        _steps = stepsByBoss.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<InfluenceStep>)[.. kv.Value.OrderBy(s => s.Progress)]);

        // Load Eldritch-influenced MonsterPacks (atlasprimordialinfluence-*) & their MonsterPackEntries.
        var packsByBoss = new Dictionary<PrimordialBoss, List<EldritchPack>>
        {
            [PrimordialBoss.Tangle] = [],
            [PrimordialBoss.CleansingFire] = [],
        };
        var varietyIdsByBoss = new Dictionary<PrimordialBoss, HashSet<string>>
        {
            [PrimordialBoss.Tangle] = new(StringComparer.Ordinal),
            [PrimordialBoss.CleansingFire] = new(StringComparer.Ordinal),
        };
        if (ClientTables.Has("MonsterPacks") && ClientTables.Has("MonsterPackEntries"))
        {
            var packEntries = new Dictionary<int, List<(int VarietyRow, int Value, int Flag)>>();
            foreach (var e in ClientTables.Table("MonsterPackEntries"))
            {
                if (e.IntOrNull("MonsterPacksKey") is not int packKey
                    || e.IntOrNull("MonsterVarietiesKey") is not int varKey) continue;
                int flag = e.IntOrNull("Flag") ?? 1;
                int value;
                if (flag == 0)
                {
                    // Flag 0 is a fixed member count, not a weight: missing or non-positive counts spawn none.
                    value = e.IntOrNull("Weight") ?? 0;
                    if (value <= 0) continue;
                    value = Math.Min(value, MaxPackMembers);
                }
                else
                {
                    value = e.IntOrNull("Weight") ?? 100;
                    if (value <= 0) continue;
                }
                if (!packEntries.TryGetValue(packKey, out var list))
                    packEntries[packKey] = list = [];
                list.Add((varKey, value, flag));
            }
            var varietyTable = ClientTables.Has("MonsterVarieties") ? ClientTables.Table("MonsterVarieties") : null;
            int pIdx = 0;
            foreach (var p in ClientTables.Table("MonsterPacks"))
            {
                int row = pIdx++;
                string id = p.Text("Id") ?? "";
                if (!id.StartsWith("atlasprimordialinfluence-", StringComparison.OrdinalIgnoreCase)) continue;
                PrimordialBoss boss = id.Contains("tangle", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("doom", StringComparison.OrdinalIgnoreCase)
                    ? PrimordialBoss.Tangle
                    : id.Contains("cleansingfire", StringComparison.OrdinalIgnoreCase)
                        || id.Contains("blackstar", StringComparison.OrdinalIgnoreCase)
                        ? PrimordialBoss.CleansingFire
                        : PrimordialBoss.None;
                if (boss == PrimordialBoss.None) continue;
                var rawEntries = packEntries.GetValueOrDefault(row) ?? [];
                if (rawEntries.Count == 0) continue;
                var entries = rawEntries.Select(e => (e.VarietyRow, e.Value)).ToArray();
                var fixedList = new List<(int VarietyRow, int Count)>();
                int fixedTotal = 0;
                foreach (var e in rawEntries)
                {
                    if (e.Flag != 0 || fixedTotal >= MaxPackMembers) continue;
                    int take = Math.Min(e.Value, MaxPackMembers - fixedTotal);
                    if (take <= 0) continue;
                    fixedList.Add((e.VarietyRow, take));
                    fixedTotal += take;
                }
                var fixedEntries = fixedList.ToArray();
                var randomEntries = rawEntries.Where(e => e.Flag != 0).Select(e => (e.VarietyRow, e.Value)).ToArray();
                int minCount = Math.Clamp(p.IntOrNull("MinCount") ?? 3, 0, MaxPackMembers);
                int maxCount = Math.Clamp(p.IntOrNull("MaxCount") ?? 6, minCount, MaxPackMembers);
                int bossChance = Math.Clamp(p.IntOrNull("BossMonsterSpawnChance") ?? 0, 0, 100);
                int bossCount = Math.Clamp(p.IntOrNull("BossMonsterCount") ?? 0, 0, MaxPackMembers);
                int[] bossVars = [.. p.Ints("BossMonster_MonsterVarietiesKeys")];
                packsByBoss[boss].Add(new EldritchPack(row, id, boss, minCount, maxCount, entries, bossVars)
                {
                    BossChance = bossChance,
                    BossCount = bossCount,
                    FixedEntries = fixedEntries,
                    RandomEntries = randomEntries,
                });
                if (varietyTable is not null)
                {
                    foreach (var (vRow, _) in entries)
                        if (vRow >= 0 && vRow < varietyTable.Count && varietyTable[vRow].Text("Id") is { Length: > 0 } vid)
                            varietyIdsByBoss[boss].Add(vid);
                    foreach (int bRow in bossVars)
                        if (bRow >= 0 && bRow < varietyTable.Count && varietyTable[bRow].Text("Id") is { Length: > 0 } vid)
                            varietyIdsByBoss[boss].Add(vid);
                }
            }
        }
        _packs = packsByBoss.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<EldritchPack>)kv.Value);
        _varietyIds = varietyIdsByBoss;

        // AtlasInfluenceSets -> InfluencePack -> AtlasInfluenceData count range (__col9..__col10).
        var influenceSets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("AtlasInfluenceSets"))
        {
            foreach (var row in ClientTables.Table("AtlasInfluenceSets"))
            {
                string id = row.Text("Id") ?? "";
                int[] packs = [.. row.Ints("InfluencePacks")];
                if (id.Length > 0 && packs.Length > 0) influenceSets[id] = packs[0];
            }
        }
        var influenceRanges = new Dictionary<int, (int Min, int Max)>();
        if (ClientTables.Has("AtlasInfluenceData"))
        {
            foreach (var row in ClientTables.Table("AtlasInfluenceData"))
            {
                int pack = row.IntOrNull("InfluencePack") ?? -1;
                int rawMin = row.IntOrNull("__col9") ?? 0;
                int rawMax = row.IntOrNull("__col10") ?? 0;
                if (pack < 0 || rawMin <= 0 || rawMax < rawMin) continue;
                int min = Math.Min(rawMin, MaxPackCenters);
                int max = Math.Min(rawMax, MaxPackCenters);
                if (max >= min) influenceRanges[pack] = (min, max);
            }
        }
        var packCountRanges = new Dictionary<(PrimordialBoss Boss, string SetId), (int Min, int Max)>(PackCountKeyComparer.Instance);
        foreach (var (setId, setPack) in influenceSets)
        {
            PrimordialBoss setBoss = setId.StartsWith("Tangle", StringComparison.OrdinalIgnoreCase)
                ? PrimordialBoss.Tangle
                : setId.StartsWith("CleansingFire", StringComparison.OrdinalIgnoreCase)
                    ? PrimordialBoss.CleansingFire
                    : PrimordialBoss.None;
            if (setBoss == PrimordialBoss.None || !influenceRanges.TryGetValue(setPack, out var range)) continue;
            packCountRanges[(setBoss, setId)] = range;
        }
        _packCountRanges = packCountRanges;
    }

    // ---- Transient Area Quest Flags ----

    /// <summary>Transient <c>GameEvents.AreaQuestFlags</c>: grants <c>InTangleArena</c> (1900) / <c>InCleansingFireArena</c>
    /// (1901) inside the Primordial boss arenas and <c>TanglePortalsOpen</c> (986) / <c>CleansingFirePortalsOpen</c> (987)
    /// whenever the character has live portals open to those arenas (zero per-call allocation).</summary>
    public static IReadOnlyList<string> AreaQuestFlags(Player player)
    {
        string areaId = player.Layout.Id;
        bool inTangle = areaId is TangleMiniBossArea or TangleBossArea;
        bool inCleansing = !inTangle && areaId is CleansingMiniBossArea or CleansingBossArea;
        var open = MapDevice.OpenOf(CharacterName(player));
        bool tangleOpen = open is { PortalsLeft: > 0, Area.Id: TangleMiniBossArea or TangleBossArea };
        bool cleansingOpen = open is { PortalsLeft: > 0, Area.Id: CleansingMiniBossArea or CleansingBossArea };
        if (inTangle) return tangleOpen ? TangleArenaAndPortalFlags : TangleArenaFlags;
        if (inCleansing) return cleansingOpen ? CleansingArenaAndPortalFlags : CleansingArenaFlags;
        if (tangleOpen) return TanglePortalFlags;
        if (cleansingOpen) return CleansingPortalFlags;
        return NoAreaFlags;
    }

    // ---- Eldritch Pack Spawning (AreaPopulated) ----

    static double EldritchPackSizeFactor(PrimordialBoss boss, MapMods? mods)
    {
        long specific = mods?.Get(boss == PrimordialBoss.Tangle
            ? Stat.MapTangleInfluencePackSizePlusPct
            : Stat.MapCleansingFireInfluencePackSizePlusPct) ?? 0;
        long influencePackSizePct = specific + (specific == 0 ? mods?.Get(Stat.MapInfluencePackSizePlusPct) ?? 0 : 0);
        double mapPackSizeFactor = mods?.PackSizeFactor ?? 1.0;
        if (!double.IsFinite(mapPackSizeFactor) || mapPackSizeFactor < 0) mapPackSizeFactor = 1.0;
        return mapPackSizeFactor * Math.Max(0.25, 1.0 + influencePackSizePct / 100.0);
    }

    static int RollInclusive(int min, int max, Random rng, int cap)
    {
        min = Math.Clamp(min, 0, cap);
        max = Math.Clamp(max, min, cap);
        return min == max ? min : rng.Next(min, max + 1);
    }

    static (int Min, int Max) PackCountRange(PrimordialBoss boss, Player player)
    {
        string prefix = boss == PrimordialBoss.Tangle ? "Tangle" : "CleansingFire";
        int progress = CurrentStoryStep(player, boss)?.Progress ?? 0;
        string setId = progress <= 0 ? prefix + "InitialPacks"
            : progress == 1 ? prefix + "InitialPacks2"
            : prefix + Math.Clamp(progress - 1, 1, 8);
        if (!_packCountRanges.TryGetValue((boss, setId), out var range)) range = (12, 12);
        int min = Math.Clamp(range.Min, 0, MaxPackCenters);
        return (min, Math.Clamp(range.Max, min, MaxPackCenters));
    }

    internal static Player? CurrentParticipant(InstanceState? instance, GameArea? area, Player? preferred = null)
    {
        if (instance is null || area is null) return null;
        if (preferred is { Closed: false, LeavingArea: false, Connection.PlayerSent: true } p
            && ReferenceEquals(p.Instance, instance) && ReferenceEquals(p.Area, area))
            return p;
        foreach (var peer in instance.InGamePlayers())
            if (ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area))
                return peer;
        return null;
    }

    /// <summary>Spawns Eldritch-influenced monster packs into an eligible Tangle or Cleansing Fire Atlas map.
    /// The three pack types are sampled uniformly from the boss's rows; only random members use pack entry weights,
    /// fixed entries use their count, and pack-boss chance comes from <c>BossMonsterSpawnChance</c> (the old
    /// Tentacle Mass / Flame Wraith chance modifiers no longer affect champions).</summary>
    public static async Task OnAreaPopulated(AreaPopulated area)
    {
        var player = area.Player;
        if (global::Game.MapRunOf(player) is not { Atlas: true } run) return;
        var boss = BossFromOption(run.BossOption);
        if (boss == PrimordialBoss.None) return;
        if (!global::Game.IsBossOptionEligible(run.BossOption, run.Area.Tier, run.Mods.MapRarity)) return;

        var instance = player.Instance;
        var world = player.Area;
        bool Current() => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance)
            && ReferenceEquals(player.Area, world);
        var ctx = GetOrCreateContext(player, boss, run.Area.Tier);
        if (!_packs.TryGetValue(boss, out var packPool) || packPool.Count == 0) return;

        var layout = player.Layout;
        if (layout.Walkable is not { } walkable) return;

        var mods = global::Game.MapModsOf(player);
        double packSizeFactor = EldritchPackSizeFactor(boss, mods);
        var (minPackCount, maxPackCount) = PackCountRange(boss, player);
        var rng = new Random(unchecked((int)area.Seed ^ ((int)boss * 0x454C4452) ^ 0x1F123BB5));
        int packCount = RollInclusive(minPackCount, maxPackCount, rng, MaxPackCenters);

        // The client's influenced area draws three pack types from the eight rows of its boss; the types are
        // sampled uniformly, while random members inside a pack use their MonsterPackEntries weights.
        var selectedPacks = new List<EldritchPack>(Math.Min(3, packPool.Count));
        var candidates = Enumerable.Range(0, packPool.Count).ToList();
        for (int i = 0; i < 3 && candidates.Count > 0; i++)
        {
            int pick = rng.Next(candidates.Count);
            selectedPacks.Add(packPool[candidates[pick]]);
            candidates.RemoveAt(pick);
        }
        var centers = PickPackCenters(layout, walkable, area.Taken, packCount, rng);
        byte monsterLevel = (byte)Math.Clamp(area.Level > 0 ? area.Level : (run.Area.Level > 0 ? run.Area.Level : 68), 1, 100);
        lock (ctx.Gate)
        {
            ctx.MonsterLevel = monsterLevel;
            ctx.PackTypes = selectedPacks;
            Persist(ctx);
        }

        int totalSpawned = 0;
        (int X, int Y)? firstSpawned = null;
        foreach (var center in centers)
        {
            if (!Current()) return;
            int spawned = await SpawnInfluencePack(player, instance, world, layout, ctx,
                selectedPacks[rng.Next(selectedPacks.Count)], monsterLevel, center, rng, packSizeFactor, bulk: true);
            if (!Current()) return;
            if (spawned > 0 && firstSpawned is null)
            {
                firstSpawned = center;
                int chance = boss == PrimordialBoss.Tangle ? mods?.Get(Stat.MapTangleDoubleProgressChancePct) ?? 0 : 0;
                if (chance > 0)
                {
                    int delta = rng.Next(100) < chance ? 2 : 1;
                    lock (ctx.Gate)
                    {
                        if (ctx.TrackerDelta == 0) ctx.TrackerDelta = delta;
                        Persist(ctx);
                    }
                    if (ctx.TrackerDelta == 2 && !MirageAfterMapBoss(player, run))
                        await TryAdvanceRepeatableTrack(player, ctx, boss, run.Area.Tier,
                            new MonsterInfo("", "Etched by Acid", monsterLevel, MonsterRarity.Normal, center.X, center.Y),
                            EldritchAltars.InstanceClients(player), rng, deferInvitationToBoss: true);
                }
            }
            totalSpawned += spawned;
        }

        if (!Current()) return;
        if (firstSpawned is { } first)
            await EldritchAltars.TrySpawnFirstInfluenceAltar(player, ctx, first, rng);
        if (totalSpawned > 0)
            Console.WriteLine($"[atlas] {layout.Id}: spawned {totalSpawned} {boss} Eldritch monster(s) across {ctx.PackRemaining.Count} pack(s)");
    }

    internal static Task SpawnAltarPack(Player player, InstanceContext ctx, (int X, int Y) at) =>
        SpawnAltarPack(player, ctx, at, player.Instance, player.Area, player.Layout);

    internal static async Task SpawnAltarPack(Player player, InstanceContext ctx, (int X, int Y) at,
        InstanceState? instance, GameArea? area, AreaLayout? layout)
    {
        var types = ctx.PackTypes;
        if (types.Count == 0 || instance is null || area is null) return;
        var participant = CurrentParticipant(instance, area, player);
        if (participant is null) return;
        layout ??= participant.Layout;
        var rng = global::Game.AreaRng(participant);
        byte level = ctx.MonsterLevel != 0
            ? ctx.MonsterLevel
            : (byte)Math.Clamp(global::Game.MapRunOf(participant)?.Area.Level is > 0 and var mapLevel ? mapLevel : 68, 1, 100);
        var mods = global::Game.MapModsOf(participant);
        await SpawnInfluencePack(participant, instance, area, layout, ctx, types[rng.Next(types.Count)], level, at, rng,
            EldritchPackSizeFactor(ctx.Boss, mods), bulk: false, pinnedLayout: true,
            resolveParticipant: () => CurrentParticipant(instance, area, player));
    }

    static List<(int VarietyRow, MonsterRarity Rarity)> BuildPackMembers(EldritchPack pack, double sizeFactor, Random rng)
    {
        var members = new List<(int VarietyRow, MonsterRarity Rarity)>();
        int remaining = MaxPackMembers;
        var packRarity = rng.Next(100) < 25 ? MonsterRarity.Magic : MonsterRarity.Normal;
        foreach (var (varietyRow, rawCount) in pack.FixedEntries)
        {
            if (remaining <= 0) break;
            int count = Math.Clamp(rawCount, 0, remaining);
            for (int i = 0; i < count; i++) members.Add((varietyRow, packRarity));
            remaining -= count;
        }
        int rolled = RollInclusive(pack.MinCount, pack.MaxCount, rng, MaxPackMembers);
        double factor = double.IsFinite(sizeFactor) ? Math.Max(0.25, sizeFactor) : 1.0;
        double scaled = rolled * factor;
        int variable = scaled >= MaxPackMembers ? MaxPackMembers : (int)Math.Round(scaled);
        if (pack.FixedEntries.Count == 0 && variable == 0 && pack.MaxCount > 0 && pack.RandomEntries.Count > 0)
            variable = 1;
        variable = Math.Min(variable, remaining);
        var randomPool = pack.RandomEntries.Count > 0 ? pack.RandomEntries
            : pack.FixedEntries.Count == 0 ? pack.Entries : [];
        if (variable > 0 && randomPool.Count > 0)
        {
            int added = 0;
            for (int i = 0; i < variable; i++)
            {
                int row = PickWeightedVariety(randomPool, rng);
                if (row < 0) continue;
                members.Add((row, packRarity));
                added++;
            }
            remaining -= added;
        }
        if (remaining > 0 && pack.BossVarieties.Count > 0 && pack.BossCount > 0
            && rng.Next(100) < Math.Clamp(pack.BossChance, 0, 100))
        {
            int bossCount = Math.Clamp(pack.BossCount, 0, remaining);
            for (int i = 0; i < bossCount; i++)
                members.Add((pack.BossVarieties[rng.Next(pack.BossVarieties.Count)], MonsterRarity.Rare));
        }
        return members;
    }

    static async Task<int> SpawnInfluencePack(Player player, InstanceState instance, GameArea world, AreaLayout layout,
        InstanceContext ctx, EldritchPack pack, byte level, (int X, int Y) centre, Random rng, double sizeFactor,
        bool bulk, bool pinnedLayout = false, Func<Player?>? resolveParticipant = null)
    {
        bool CurrentPlayer() => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, world)
            && ReferenceEquals(player.Instance, instance);
        var initial = resolveParticipant is not null ? resolveParticipant() : (CurrentPlayer() ? player : null);
        if (initial is null || !ReferenceEquals(ContextOf(initial), ctx)) return 0;
        if (!pinnedLayout) layout = initial.Layout;
        var members = BuildPackMembers(pack, sizeFactor, rng);
        int packIndex = Interlocked.Increment(ref ctx.LastPackIndex);
        int spawned = 0;
        // Hold one slot while admissions are open. Only the final decrement can complete the pack.
        lock (ctx.Gate) ctx.PendingPackAdmissions.Add(packIndex);
        ctx.PackRemaining[packIndex] = 1;
        Persist(ctx);
        try
        {
            foreach (var (varietyRow, rarity) in members)
            {
                var participant = resolveParticipant is not null ? resolveParticipant() : (CurrentPlayer() ? player : null);
                if (participant is null) break;
                var variety = global::Game.Monsters.Find(varietyRow.ToString());
                if (variety is not { Supported: true }) continue;
                var cell = layout.Near((centre.X + rng.Next(-4, 5), centre.Y + rng.Next(-4, 5)));
                if (layout.Walkable?.Invoke(cell.X, cell.Y) != true || layout.InFeatureArea(cell.X, cell.Y)) continue;
                var chosen = participant;
                bool CurrentMember() => resolveParticipant is not null
                    ? ReferenceEquals(CurrentParticipant(instance, world, chosen), chosen)
                    : CurrentPlayer();
                await global::Game.SpawnInstancePackMember(chosen, variety, level, rarity, cell, bulk, CurrentMember, Admit);
            }
        }
        finally
        {
            int remaining;
            lock (ctx.Gate)
            {
                ctx.PendingPackAdmissions.Remove(packIndex);
                remaining = ctx.PackRemaining.AddOrUpdate(packIndex, 0, static (_, count) => count - 1);
                if (spawned == 0) ctx.PackRemaining.TryRemove(packIndex, out _);
            }
            if (spawned > 0 && remaining == 0)
            {
                var preferred = resolveParticipant is not null ? resolveParticipant() : player;
                var owner = CurrentParticipant(instance, world, preferred);
                if (owner is not null) await EldritchAltars.TrySpawnAltarAt(owner, ctx, centre);
            }
            Persist(ctx);
        }
        return spawned;

        void Admit(uint id, SpawnedMonster monster)
        {
            spawned++;
            lock (ctx.Gate)
            {
                ctx.PackRemaining.AddOrUpdate(packIndex, 1, static (_, count) => count + 1);
                ctx.EldritchMonsters[id] = packIndex;
                if (ctx.ActiveMinionCombatStats.Count > 0)
                    monster.SetTemporaryStats("eldritch.altar", new Dictionary<uint, int>(ctx.ActiveMinionCombatStats));
            }
        }
    }

    static List<(int X, int Y)> PickPackCenters(AreaLayout layout, Func<int, int, bool> walkable,
        IReadOnlyList<(int X, int Y)> taken, int count, Random rng)
    {
        count = Math.Clamp(count, 0, MaxPackCenters);
        var centers = new List<(int X, int Y)>(count);
        int w = layout.GridW, h = layout.GridH;
        if (w <= 0 || h <= 0) return centers;
        int attempts = count * 40;
        for (int a = 0; a < attempts && centers.Count < count; a++)
        {
            int x = rng.Next(4, Math.Max(5, w - 4));
            int y = rng.Next(4, Math.Max(5, h - 4));
            if (!walkable(x, y) || layout.InFeatureArea(x, y)) continue;
            long dxSpawn = x - layout.SpawnX, dySpawn = y - layout.SpawnY;
            if (dxSpawn * dxSpawn + dySpawn * dySpawn < 20 * 20) continue;
            bool tooClose = false;
            foreach (var c in centers)
            {
                long dx = x - c.X, dy = y - c.Y;
                if (dx * dx + dy * dy < 18 * 18) { tooClose = true; break; }
            }
            if (!tooClose) centers.Add((x, y));
        }
        // Fallback near existing pack spots if map geometry is sparse.
        if (centers.Count == 0 && taken.Count > 0)
        {
            int step = Math.Max(1, taken.Count / Math.Max(1, count));
            for (int i = 0; i < taken.Count && centers.Count < count; i += step)
            {
                var cell = layout.Near((taken[i].X + 3, taken[i].Y + 3));
                if (walkable(cell.X, cell.Y) && !layout.InFeatureArea(cell.X, cell.Y)) centers.Add(cell);
            }
        }
        return centers;
    }

    static int PickWeightedVariety(IReadOnlyList<(int VarietyRow, int Weight)> entries, Random rng)
    {
        if (entries.Count == 0) return -1;
        long total = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            int weight = entries[i].Weight;
            if (weight <= 0) continue;
            total = total > long.MaxValue - weight ? long.MaxValue : total + weight;
        }
        if (total <= 0) return entries[0].VarietyRow;
        long roll = rng.NextInt64(total);
        for (int i = 0; i < entries.Count; i++)
        {
            int weight = entries[i].Weight;
            if (weight <= 0) continue;
            roll -= weight;
            if (roll < 0) return entries[i].VarietyRow;
        }
        return entries[^1].VarietyRow;
    }

    // ---- Player Entry: Set Story Defeat-Boss Quest Flag if on Invitation Step ----

    public static async Task OnPlayerEntered(Player player)
    {
        // Clean up PickUp*Key flag if the player is already holding the key.
        await ReconcileCarriedInvitationFlags(player);

        if (global::Game.MapRunOf(player) is not { Atlas: true } run) return;
        var boss = BossFromOption(run.BossOption);
        if (boss == PrimordialBoss.None) return;
        if (!global::Game.IsBossOptionEligible(run.BossOption, run.Area.Tier, run.Mods.MapRarity)) return;

        var ctx = GetOrCreateContext(player, boss, run.Area.Tier);
        // Replay any already-spawned Eldritch Altars in this instance for re-entering or late-joining players.
        await EldritchAltars.ReplayAltarsToPlayer(player, ctx);

        // If on a story invitation step (Progress 2 = T11+ or Progress 7 = T16), set TangleDefeatMapBoss / CleansingFireDefeatMapBoss.
        var step = CurrentStoryStep(player, boss);
        if (step is { DefeatBossQuestFlagRow: int qfRow } && run.Area.Tier >= step.MinMapTier
            && _questFlagNames.TryGetValue(qfRow, out string? qfName) && qfName.Length > 0
            && !ClientHasQuestFlag(player, qfName))
        {
            await SetQuestFlags(player, [qfName], on: true);
        }
    }

    static async Task ReconcileCarriedInvitationFlags(Player player)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        bool hasTangleKey1 = false, hasTangleKey2 = false, hasCleansingKey1 = false, hasCleansingKey2 = false;
        foreach (var (_, entry) in QuestItems.Carried(items))
        {
            switch (catalog.ByHash(entry.Item.TypeHash)?.Id)
            {
                case QuestWrithingInvitationId: hasTangleKey1 = true; break;
                case QuestScreamingInvitationId: hasTangleKey2 = true; break;
                case QuestPolaricInvitationId: hasCleansingKey1 = true; break;
                case QuestIncandescentInvitationId: hasCleansingKey2 = true; break;
            }
        }
        var clear = new List<string>();
        if ((hasTangleKey1 || hasTangleKey2) && player.Character.HasQuestFlag(QfPickUpTangleKey)) clear.Add(QfPickUpTangleKey);
        if ((hasCleansingKey1 || hasCleansingKey2) && player.Character.HasQuestFlag(QfPickUpCleansingKey)) clear.Add(QfPickUpCleansingKey);
        if (!hasTangleKey1 && player.Character.HasQuestFlag(QfHaveTangleKey1)) clear.Add(QfHaveTangleKey1);
        if (!hasTangleKey2 && player.Character.HasQuestFlag(QfHaveTangleKey2)) clear.Add(QfHaveTangleKey2);
        if (!hasCleansingKey1 && player.Character.HasQuestFlag(QfHaveCleansingKey1)) clear.Add(QfHaveCleansingKey1);
        if (!hasCleansingKey2 && player.Character.HasQuestFlag(QfHaveCleansingKey2)) clear.Add(QfHaveCleansingKey2);
        if (clear.Count > 0) await SetQuestFlags(player, clear, on: false);
    }

    // ---- Story Progression & Repeatable 28-Map Tracker ----

    /// <summary>Resolves the player's current <see cref="InfluenceStep"/> (<c>Progress 0..8</c>) from
    /// <c>AtlasPrimordialBossInfluence</c> and <c>Player.Character.LeagueQuestFlags</c>, or null if not yet unlocked.</summary>
    public static InfluenceStep? CurrentStoryStep(Player player, PrimordialBoss boss)
    {
        if (!_steps.TryGetValue(boss, out var steps) || steps.Count == 0) return null;
        var flags = player.Character.LeagueQuestFlags;
        // Walk from highest step downward: the highest step whose RequiredLeagueFlag is set is the active stage.
        for (int i = steps.Count - 1; i >= 0; i--)
        {
            var step = steps[i];
            if (step.RequiredLeagueFlag == 0 || flags.Contains(step.RequiredLeagueFlag))
            {
                // For non-boss story steps (0, 1, 3..6), if NextLeagueFlag is already set, move on.
                if (step.Progress < 8 && step.NextLeagueFlag != UnusedLeagueFlagSentinel && flags.Contains(step.NextLeagueFlag))
                    continue;
                return step;
            }
        }
        return null;
    }

    /// <summary>Advances Eldritch story progression (non-boss story steps 0, 1, 3..6) and the repeatable 28-map
    /// Eldritch witness counter on first influenced pack engagement, leaving 14/28 invitation milestones unconsumed
    /// until the Map Boss dies.</summary>
    public static Task OnEldritchMonsterKilled(Player player, InstanceContext ctx, MonsterInfo monster) =>
        OnEldritchMonsterKilled(player, ctx, monster, null);

    public static async Task OnEldritchMonsterKilled(Player player, InstanceContext ctx, MonsterInfo monster,
        IReadOnlyList<Player>? peers)
    {
        if (global::Game.MapRunOf(player) is not { Atlas: true } run || MirageAfterMapBoss(player, run)) return;
        var livePeers = peers ?? [player];
        if (!ctx.StoryStepAdvanced)
            await TryAdvanceStoryNonBossStep(player, ctx, run.Area.Tier, livePeers);
        if (!ctx.TrackerStepAdvanced)
            await TryAdvanceRepeatableTrack(player, ctx, ctx.Boss, run.Area.Tier, monster, livePeers,
                rng: null, deferInvitationToBoss: true);
    }

    // A Mirage copies its map with the map boss. Its Eldritch progress counts while the map's own boss lives, so
    // killing the Mirage's boss first gives a second invitation and the other order does not (the wiki's Mirage page).
    // The run is the source map's, shared by its Mirage.
    static readonly ConditionalWeakTable<object, object> MapBossesDead = new();

    static bool MirageAfterMapBoss(Player player, object run) =>
        global::Game.IsRecreatedArea(player) && MapBossesDead.TryGetValue(run, out _);

    /// <summary>Handles Eldritch story progression, quest invitation drops, and repeatable 28-map tracker advancement
    /// when a map boss is killed in an Eldritch-influenced map.</summary>
    public static async Task OnMapBossKilled(Player player, MonsterInfo monster, IReadOnlyList<Player> peers)
    {
        if (global::Game.MapRunOf(player) is not { Atlas: true } run) return;
        var boss = BossFromOption(run.BossOption);
        if (boss == PrimordialBoss.None) return;
        if (!global::Game.IsBossOptionEligible(run.BossOption, run.Area.Tier, run.Mods.MapRarity)) return;
        if (MirageAfterMapBoss(player, run)) return;
        if (!global::Game.IsRecreatedArea(player)) MapBossesDead.AddOrUpdate(run, run);

        var ctx = GetOrCreateContext(player, boss, run.Area.Tier);
        lock (ctx.Gate)
        {
            ctx.MapBossDead = true;
            Persist(ctx);
        }
        int tier = run.Area.Tier;
        var at = (monster.X, monster.Y);

        // 1. Story non-boss step (if not already advanced earlier by an Eldritch pack kill).
        if (!ctx.StoryStepAdvanced)
            await TryAdvanceStoryNonBossStep(player, ctx, tier, peers);

        // 2. Story boss invitation step (Progress 2 T11+ -> Writhing/Polaric; Progress 7 T16 -> Screaming/Incandescent).
        if (!ctx.QuestInvitationDropped)
        {
            var step = CurrentStoryStep(player, boss);
            if (step is { QuestItemRow: int questItemRow } && tier >= step.MinMapTier
                && _baseItemIds.TryGetValue(questItemRow, out string? itemId) && itemId.Length > 0)
            {
                lock (ctx.Gate)
                {
                    ctx.QuestInvitationDropped = true;
                    Persist(ctx);
                }
                string pickUpFlag = boss == PrimordialBoss.Tangle ? QfPickUpTangleKey : QfPickUpCleansingKey;
                string defeatFlag = boss == PrimordialBoss.Tangle ? QfTangleDefeatMapBoss : QfCleansingDefeatMapBoss;
                string haveFlag = (boss, step.Progress) switch
                {
                    (PrimordialBoss.Tangle, 2) => QfHaveTangleKey1,
                    (PrimordialBoss.Tangle, _) => QfHaveTangleKey2,
                    (PrimordialBoss.CleansingFire, 2) => QfHaveCleansingKey1,
                    _ => QfHaveCleansingKey2,
                };
                foreach (var peer in peers)
                {
                    if (CurrentStoryStep(peer, boss)?.Progress != step.Progress) continue;
                    if (ClientHasQuestFlag(peer, haveFlag)) continue;
                    await global::Game.DropQuestItem(peer, itemId, at, monster.Name);
                    if (ClientHasQuestFlag(peer, defeatFlag))
                        await SetQuestFlags(peer, [defeatFlag], on: false);
                    await SetQuestFlags(peer, [pickUpFlag], on: true);
                }
                return;
            }
        }

        // 3. Repeatable 28-map track (Progress 8: LQF 212 Tangle / LQF 328 Cleansing Fire already set, T14+).
        // Non-milestone peers advance on first influenced pack engagement; milestone peers (14/28) and peers who
        // reached the boss without an earlier pack kill advance and drop invitations atomically here.
        await TryAdvanceRepeatableTrack(player, ctx, boss, tier, monster, peers, rng: null, deferInvitationToBoss: false);
    }

    static async Task TryAdvanceStoryNonBossStep(Player player, InstanceContext ctx, int tier, IReadOnlyList<Player>? peers = null)
    {
        var step = CurrentStoryStep(player, ctx.Boss);
        if (step is null || step.Progress >= 8 || step.QuestItemRow is not null
            || step.NextLeagueFlag == UnusedLeagueFlagSentinel || tier < step.MinMapTier)
            return;

        lock (ctx.Gate)
        {
            if (ctx.StoryStepAdvanced) return;
            ctx.StoryStepAdvanced = true;
            Persist(ctx);
        }

        foreach (var peer in peers ?? [player])
        {
            var peerStep = CurrentStoryStep(peer, ctx.Boss);
            if (peerStep is null || peerStep.Progress != step.Progress || peerStep.NextLeagueFlag == UnusedLeagueFlagSentinel)
                continue;
            await SetLeagueQuestFlags(peer, [peerStep.NextLeagueFlag], on: true);
            await AtlasFeature.Refresh(peer);
        }
    }

    /// <summary>Advances the post-story 28-map (50 HardMode) repeatable Eldritch tracker, drops tradeable
    /// mini-boss/pinnacle invitations at 14 and 28 (25 and 50 HardMode), resets at cap, and sends the <c>0x01a3</c>
    /// (<c>sections = 0</c>) tracker update with preserved Scried Map Pairs. When <paramref name="deferInvitationToBoss"/>
    /// is true (first influenced pack kill), milestone peers reaching 14 or 28 are left unconsumed in storage until
    /// <see cref="OnMapBossKilled"/> so leaving, dying, or reloading never destroys an invitation.</summary>
    public static Task TryAdvanceRepeatableTrack(Player player, InstanceContext ctx, PrimordialBoss boss,
        int tier, MonsterInfo monster, IReadOnlyList<Player> peers, Random? rng = null) =>
        TryAdvanceRepeatableTrack(player, ctx, boss, tier, monster, peers, rng, deferInvitationToBoss: false);

    public static async Task TryAdvanceRepeatableTrack(Player player, InstanceContext ctx, PrimordialBoss boss,
        int tier, MonsterInfo monster, IReadOnlyList<Player> peers, Random? rng, bool deferInvitationToBoss)
    {
        if (!_bosses.TryGetValue(boss, out var config)) return;
        var repeatStep = _steps.TryGetValue(boss, out var list) ? list.FirstOrDefault(s => s.Progress == 8) : null;
        int minTier = repeatStep?.MinMapTier ?? 14;
        if (tier < minTier) return;

        // Collect eligible peers that have not yet been handled in this phase (fast O(1) RAM skip on subsequent pack kills).
        List<(Player Peer, string Key)> pending = [];
        int delta;
        lock (ctx.Gate)
        {
            if (ctx.TrackerStepAdvanced) return;
            foreach (var peer in peers)
            {
                if (!peer.Character.LeagueQuestFlags.Contains(config.StoryCompleteLeagueFlag)) continue;
                string key = peer.Character.Account ?? CharacterName(peer);
                if (ctx.TrackerAdvancedPeers.Contains(key)) continue;
                if (deferInvitationToBoss && ctx.DeferredMilestonePeers.Contains(key)) continue;
                pending.Add((peer, key));
            }
            if (pending.Count == 0)
            {
                if (!deferInvitationToBoss)
                {
                    ctx.TrackerStepAdvanced = true;
                    Persist(ctx);
                }
                return;
            }
            if (ctx.TrackerDelta == 0)
            {
                var areaStats = global::Game.MapModsOf(player);
                int doubleChance = areaStats?.Get(boss == PrimordialBoss.Tangle
                    ? Stat.MapTangleDoubleProgressChancePct
                    : Stat.MapCleansingFireDoubleProgressChancePct) ?? 0;
                ctx.TrackerDelta = doubleChance > 0 && (rng ?? Random.Shared).Next(100) < doubleChance ? 2 : 1;
            }
            delta = ctx.TrackerDelta;
            if (!deferInvitationToBoss) ctx.TrackerStepAdvanced = true;
            Persist(ctx);
        }

        string trackerKey = boss == PrimordialBoss.Tangle ? TangleTrackerKey : CleansingTrackerKey;
        int maxSteps = ctx.HardMode ? 50 : 28;
        int miniStep = maxSteps / 2; // 14 (25 HardMode)

        string miniInvId = _baseItemIds.GetValueOrDefault(config.MiniBossInvitationRow,
            boss == PrimordialBoss.Tangle ? TradeWrithingInvitationId : TradePolaricInvitationId);
        string bossInvId = _baseItemIds.GetValueOrDefault(config.BossInvitationRow,
            boss == PrimordialBoss.Tangle ? TradeScreamingInvitationId : TradeIncandescentInvitationId);

        foreach (var (peer, key) in pending)
        {
            var modPeer = PlayerOf(peer);
            var data = WorldOf(modPeer).AccountData;
            bool advanced = false, deferred = false, dropMini = false, dropBoss = false;
            Saves.Atomically(() =>
            {
                lock (ctx.Gate)
                {
                    if (ctx.TrackerAdvancedPeers.Contains(key)) return;
                    if (deferInvitationToBoss && ctx.DeferredMilestonePeers.Contains(key)) return;
                }
                int cur = int.TryParse(data.Get(trackerKey), out int parsed) ? Math.Clamp(parsed, 0, maxSteps) : 0;
                int next = cur + delta;
                bool hitsMini = cur < miniStep && next >= miniStep;
                bool hitsBoss = !hitsMini && next >= maxSteps;
                if (deferInvitationToBoss && (hitsMini || hitsBoss))
                {
                    lock (ctx.Gate)
                    {
                        ctx.DeferredMilestonePeers.Add(key);
                        Persist(ctx);
                    }
                    deferred = true;
                    return;
                }
                if (hitsMini)
                {
                    dropMini = true;
                    next = miniStep; // never skip past the mini-boss invitation milestone
                }
                else if (hitsBoss)
                {
                    dropBoss = true;
                    next = 0;
                }
                data.Change(trackerKey, _ => next.ToString());
                lock (ctx.Gate)
                {
                    ctx.TrackerAdvancedPeers.Add(key);
                    ctx.DeferredMilestonePeers.Remove(key);
                    Persist(ctx);
                }
                advanced = true;
            });
            if (deferred || !advanced) continue;
            if (dropMini && miniInvId.Length > 0)
                await global::Game.DropGroundItem(peer, miniInvId, (monster.X, monster.Y), monster.Name);
            if (dropBoss && bossInvId.Length > 0)
                await global::Game.DropGroundItem(peer, bossInvId, (monster.X, monster.Y), monster.Name);
            var (tangle, cleansing) = AtlasFeature.PrimordialTrackerCounts(data);
            byte stones = AtlasProgress.VoidstoneMask(AtlasFeature.SlotsOf(modPeer));
            await Send(peer, AtlasProgress.TrackerDeltaMessage(stones, tangle, cleansing, AtlasProgress.ScryPairs(data)),
                $"0x01a3 Atlas Eldritch witness delta (tangle {tangle}, cleansing {cleansing}, voidstones 0x{stones:X2})");
        }
    }

    // The map device walks the influence rows in order. Party credit can skip earlier rows, leaving
    // the client on a story step even after the server has unlocked the repeatable track.
    internal static List<int>? AddStoryPrerequisites(Player player, PrimordialBoss boss, List<int>? pending)
    {
        if (!_steps.TryGetValue(boss, out var steps)) return pending;
        var flags = player.Character.LeagueQuestFlags;
        lock (flags)
        {
            bool reached = false;
            for (int i = steps.Count - 1; i >= 0; i--)
            {
                var step = steps[i];
                int flag = step.RequiredLeagueFlag;
                // Step zero is the beacon, earned separately from boss credit.
                if (step.Progress == 0 || flag is <= 0 or UnusedLeagueFlagSentinel) continue;
                if (flags.Contains(flag) || pending?.Contains(flag) == true) reached = true;
                else if (reached) (pending ??= []).Add(flag);
            }
        }
        return pending;
    }

    internal static bool IsPrimordialBoss(string varietyId) =>
        varietyId is InfiniteHungerVariety or BlackStarVariety or EaterOfWorldsVariety or SearingExarchVariety;

    /// <summary>Handles kills of The Infinite Hunger, The Black Star, The Eater of Worlds, and The Searing Exarch:
    /// sets completion LQFs (<c>207</c>, <c>323</c>, <c>212+221</c>, <c>328+222</c>), clears transient arena/portal
    /// quest flags, and unlocks Voidstone Slot 2 (<c>LQF 708</c>) once BOTH <c>221</c> and <c>222</c> are earned.</summary>
    public static Task OnPrimordialBossKilled(Player player, string varietyId, IReadOnlyList<Player> peers) =>
        IsPrimordialBoss(varietyId) ? GrantBossProgress(player, varietyId, peers) : Task.CompletedTask;

    static async Task GrantBossProgress(Player player, string varietyId, IReadOnlyList<Player> peers)
    {
        // A dead spectator must not become eligible while another recipient's send is pending.
        var recipients = peers.Where(peer => AtlasFeature.EligibleForBossProgress(peer, player)).ToArray();
        foreach (var peer in recipients)
        {
            if (!AtlasFeature.EligibleForBossProgress(peer, player)) continue;
            var setLqfs = new List<int>();
            var clearQfs = new List<string>();
            switch (varietyId)
            {
                case InfiniteHungerVariety:
                    if (!peer.Character.HasLeagueQuestFlag(LqfTangleMiniBossDefeated))
                        setLqfs.Add(LqfTangleMiniBossDefeated);
                    clearQfs.AddRange([QfTanglePortalsOpen, QfPickUpTangleKey, QfHaveTangleKey1, QfTangleDefeatMapBoss]);
                    break;
                case BlackStarVariety:
                    if (!peer.Character.HasLeagueQuestFlag(LqfCleansingFireMiniBossDefeated))
                        setLqfs.Add(LqfCleansingFireMiniBossDefeated);
                    clearQfs.AddRange([QfCleansingPortalsOpen, QfPickUpCleansingKey, QfHaveCleansingKey1, QfCleansingDefeatMapBoss]);
                    break;
                case EaterOfWorldsVariety:
                    if (!peer.Character.HasLeagueQuestFlag(LqfTangleBossDefeated))
                        setLqfs.Add(LqfTangleBossDefeated);
                    if (!peer.Character.HasLeagueQuestFlag(LqfTangleWatchstone))
                        setLqfs.Add(LqfTangleWatchstone);
                    if (peer.Character.HasLeagueQuestFlag(LqfCleansingFireWatchstone)
                        && !peer.Character.HasLeagueQuestFlag(LqfEldritchVoidstoneSlot2))
                        setLqfs.Add(LqfEldritchVoidstoneSlot2);
                    clearQfs.AddRange([QfTanglePortalsOpen, QfPickUpTangleKey, QfHaveTangleKey2, QfTangleDefeatMapBoss]);
                    break;
                case SearingExarchVariety:
                    if (!peer.Character.HasLeagueQuestFlag(LqfCleansingFireBossDefeated))
                        setLqfs.Add(LqfCleansingFireBossDefeated);
                    if (!peer.Character.HasLeagueQuestFlag(LqfCleansingFireWatchstone))
                        setLqfs.Add(LqfCleansingFireWatchstone);
                    if (peer.Character.HasLeagueQuestFlag(LqfTangleWatchstone)
                        && !peer.Character.HasLeagueQuestFlag(LqfEldritchVoidstoneSlot2))
                        setLqfs.Add(LqfEldritchVoidstoneSlot2);
                    clearQfs.AddRange([QfCleansingPortalsOpen, QfPickUpCleansingKey, QfHaveCleansingKey2, QfCleansingDefeatMapBoss]);
                    break;
            }
            var boss = varietyId is InfiniteHungerVariety or EaterOfWorldsVariety
                ? PrimordialBoss.Tangle : PrimordialBoss.CleansingFire;
            AddStoryPrerequisites(peer, boss, setLqfs);
            try
            {
                if (!AtlasFeature.EligibleForBossProgress(peer, player)) continue;
                if (setLqfs.Count > 0)
                    await SetLeagueQuestFlags(peer, setLqfs, on: true);
                if (!AtlasFeature.EligibleForBossProgress(peer, player)) continue;
                // SetQuestFlags enumerates after acquiring QuestGate. A transfer can start during that wait.
                if (clearQfs.Any(peer.Character.HasQuestFlag))
                    await SetQuestFlags(peer, clearQfs.Where(flag =>
                        AtlasFeature.EligibleForBossProgress(peer, player) && peer.Character.HasQuestFlag(flag)),
                        on: false);
                if (setLqfs.Count > 0 && AtlasFeature.EligibleForBossProgress(peer, player))
                    await AtlasFeature.Refresh(peer);
            }
            catch (Exception ex) when (ex is OutputWriteFailedException or ObjectDisposedException or SocketException)
            {
                // Progress commits before notification. Keep it and continue with the remaining recipients.
            }
        }
    }

    // ---- Kirac Shop Progression Sync ----

    /// <summary>Synchronizes <see cref="KiracProgress"/> with <see cref="AtlasProgress.Completed"/> so Kirac's
    /// map vendor tier (<c>KiracLevels</c>) and gold reroll cost stay connected to Atlas map completions across
    /// boss kills, minion kills, <c>/atlas_complete</c>, and login restores.</summary>
    public static int SyncKiracProgress(Player player, ISavedData data, int? completedTier = null)
    {
        var stash = PersonalStashOf(player);
        var atlasCompleted = AtlasProgress.Completed(data);
        if (atlasCompleted.Count == 0) return 0;
        var kiracCompleted = KiracProgress.Completed(stash);
        int synced = 0;
        int fallbackTier = Math.Clamp(completedTier ?? 1, 1, 16);
        foreach (string nodeId in atlasCompleted)
        {
            if (kiracCompleted.Contains(nodeId)) continue;
            var node = AtlasProgress.Find(nodeId);
            string areaKey = node?.Areas.FirstOrDefault() ?? nodeId;
            if (kiracCompleted.Contains(areaKey)) continue;
            if (KiracProgress.Complete(stash, areaKey, fallbackTier))
            {
                kiracCompleted.Add(areaKey);
                synced++;
            }
        }
        return synced;
    }
}

using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;

namespace GameServer.Modules.Breach;

/// <summary>
/// The Genesis Tree (<c>PassiveSkillTrees#6 BrequelTree</c>, <c>ChayulaTreePassiveSkillGraph</c>):
/// 4 sub-trees (<c>BrequelPassiveSubTrees</c>: Equipment, Currency, Uniques, Misc), 4 Wombgift womb slots
/// (<c>BrequelTreeSlots</c>: <c>33919</c>, <c>41240</c>, <c>28988</c>, <c>7411</c>), tree point unlocks
/// (<c>BrequelFruitQuests</c> + <c>BodyPart1..10</c> + <c>BrequelTreePassiveUnlocks</c>), binary-verified wire
/// protocol (<c>S→C 0x02cf</c>, <c>C→S 0x02d0</c>/<c>0x02d1</c>/<c>0x02d3</c>), node allocation &amp; refund
/// validation against the PSG graph (including the 6 <c>Devoted</c>/<c>Forsaken</c> multiple-choice groups),
/// Wombgift factory (<see cref="CreateWombgift"/>), and full reward crafting evaluating all 88
/// <c>brequel_*_fruit_*</c> Genesis Tree passive stats and all 365 <c>MutatedUnique*</c> Foulborn modifiers.
/// </summary>
public static partial class BreachGenesisTree
{
    const string StateKey = "breach.genesis_tree";

    /// <summary>Binary-verified Genesis Tree opcodes (3.29.3c/d).</summary>
    public const ushort TreeStatePacketId = 0x02cf;
    public const ushort AllocateNodePacketId = 0x02d0;
    public const ushort RefundNodePacketId = 0x02d1;
    public const ushort FertilisePacketId = 0x02d3;
    public const int AllocateRefundPacketLength = 4;
    public const int FertilisePacketLength = 10;

    /// <summary>Sub-tree indices matching <c>BrequelPassiveSubTrees._row</c>.</summary>
    public const int SubTreeEquipment = 0, SubTreeCurrency = 1, SubTreeUniques = 2, SubTreeMisc = 3, SubTreeCount = 4;

    /// <summary>BaseItemTypes Ids for the 4 Wombgift types (<c>BrequelFruitTypes</c>).</summary>
    public const string EquipmentFruitId = "Metadata/Items/Chayula/EquipmentFruit";
    public const string CurrencyFruitId = "Metadata/Items/Chayula/CurrencyFruit";
    public const string UniqueItemFruitId = "Metadata/Items/Chayula/UniqueItemFruit";
    public const string MiscFruitId = "Metadata/Items/Chayula/MiscFruit";

    // Foulborn & Graft currency BaseItemTypes Ids.
    const string FoulbornAugId = "Metadata/Items/Currency/CurrencyMutatedAddModToMagic";
    const string FoulbornRegalId = "Metadata/Items/Currency/CurrencyMutatedUpgradeMagicToRare";
    const string FoulbornExaltId = "Metadata/Items/Currency/CurrencyMutatedAddModToRare";
    static readonly string[] FoulbornCurrencyIds = [FoulbornAugId, FoulbornRegalId, FoulbornExaltId];
    static readonly string[] GraftCurrencyIds =
    [
        "Metadata/Items/Currency/CurrencyBreachUpgradeUniqueFire",
        "Metadata/Items/Currency/CurrencyBreachUpgradeUniqueCold",
        "Metadata/Items/Currency/CurrencyBreachUpgradeUniqueLightning",
        "Metadata/Items/Currency/CurrencyBreachUpgradeUniquePhysical",
        "Metadata/Items/Currency/CurrencyBreachUpgradeUniqueChaos",
        "Metadata/Items/Currency/CurrencyBreachUpgradeUniqueGeneral",
        "Metadata/Items/Currency/CurrencyGraftAddModToMagic",
        "Metadata/Items/Currency/CurrencyGraftUpgradeMagicToRare",
        "Metadata/Items/Currency/CurrencyGraftAddModToRare",
        "Metadata/Items/Currency/CurrencyGraftCorrupt",
    ];
    static readonly string[] BreachSpecialUniqueNames =
    [
        "Xoph's Heart", "Xoph's Blood", "Xoph's Inception", "Xoph's Nurture", "The Formless Flame", "The Formless Inferno",
        "The Halcyon", "The Pandemonius", "Tulborn", "Tulfall", "The Snowblind Grace", "The Perfect Form",
        "Voice of the Storm", "Choir of the Storm", "Hand of Thought and Motion", "Hand of Wisdom and Action", "Esh's Mirror", "Esh's Visage",
        "The Anticipation", "The Surrender", "Uul-Netol's Kiss", "Uul-Netol's Embrace", "Uul-Netol's Vow",
        "Eye of Chayula", "Presence of Chayula", "Severed in Sleep", "United in Dream", "Skin of the Loyal", "Skin of the Lords",
        "The Red Dream", "The Red Nightmare", "The Green Dream", "The Green Nightmare", "The Blue Dream", "The Blue Nightmare",
        "The Will of Xoph", "The Will of Tul", "The Will of Esh", "The Will of Uul-Netol",
        "The Infinite Pursuit", "The Red Trail",
    ];
    static readonly string[] ShardCurrencyIds =
    [
        "Metadata/Items/Currency/CurrencyUpgradeToRareShard",
        "Metadata/Items/Currency/CurrencyRerollRareShard",
        "Metadata/Items/Currency/CurrencyUpgradeMagicToRareShard",
        "Metadata/Items/Currency/CurrencyRemoveModShard",
        "Metadata/Items/Currency/CurrencyRerollUniqueShard",
        "Metadata/Items/Currency/CurrencyAddModToRareShard",
        "Metadata/Items/Currency/CurrencyFractureRareShard",
        "Metadata/Items/Currency/CurrencyDuplicateShard",
    ];

    /// <summary>One passive node on the Genesis Tree (<c>PassiveSkills</c> where <c>BrequelSubTree IS NOT NULL</c>).</summary>
    public sealed record TreeNode(
        int Row,
        ushort GraphId,
        string Id,
        string Name,
        int SubTree,
        bool IsStart,
        bool IsWomb,
        bool IsMultipleChoice,
        bool IsMultipleChoiceOption,
        bool IsNotable,
        bool IsKeystone,
        IReadOnlyList<(uint StatKey, int Value)> Stats);

    /// <summary>Metadata for one of the 4 <c>BrequelFruitTypes</c> rows.</summary>
    public readonly record struct FruitDefinition(
        int Row,
        int SubTree,
        string BaseItemId,
        uint TypeHash,
        int BaseHivebloodCost);

    /// <summary>Persisted per-account/league Genesis Tree state.</summary>
    public sealed class SavedTreeState
    {
        public List<ushort> Allocated { get; set; } = [];
        public int TotalHarvested { get; set; }
    }

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>Name of the extracted Genesis Tree graph in <c>client.db passive_graphs</c> (can be updated to match
    /// <c>@data-framework</c>'s exact key; checked against <c>"brequel"</c>, <c>"chayula"</c>, <c>"BrequelTree"</c>).</summary>
    public static string[] CandidateGraphNames { get; set; } = ["brequel", "BrequelTree", "chayula", "ChayulaTree"];

    /// <summary>Optional Item decorator attaching Component 170 (<c>BrequelFruit</c> <c>u32 LE fleshgraftLevel</c>) when
    /// creating a Wombgift, wired once @data-framework adds the component field to <see cref="Item"/>.</summary>
    public static Func<Item, uint, Item>? AttachFruitComponent { get; set; }

    /// <summary>Optional Item decorator reading <c>BrequelFruit</c> <c>fleshgraftLevel</c> from an existing Wombgift,
    /// falling back to <see cref="Item.ItemLevel"/>.</summary>
    public static Func<Item, int?>? ReadFruitLevel { get; set; }

    /// <summary>Optional Item decorator setting <c>Mods</c> component flags bit 9 (<c>0x0200</c>, <c>Mods + 0x2e6</c>)
    /// on Foulborn Uniques so the client displays the Breach icon and <c>"Foulborn {0}"</c> prefix.</summary>
    public static Func<Item, Item>? MarkFoulbornItem { get; set; }

    /// <summary>The chance a unique from an Ancient Wombgift is Foulborn when it has a Foulborn version (poewiki: about
    /// 20%, scaled by the Genesis Tree's mutation chance). The Grasping Coffers' own chance is not published; their
    /// uniques use this base chance too (our rule).</summary>
    internal const double FoulbornBaseChance = 0.20;

    /// <summary>A Foulborn copy of a dropped unique with <paramref name="count"/> of its originals replaced
    /// (<see cref="MutatedUniqueCatalog.Mutate"/>), or null when it has no Foulborn version.</summary>
    internal static Item? FoulbornCopy(Player player, Item item, int count, Random rng, bool mirage = false) =>
        UniquesFor(player).DefinitionOf(item) is { } definition ? Foulborn(item, definition.Name, ItemsFor(player).Mods, count, rng, mirage) : null;

    /// <summary>The Afarud and Restored Maraketh uniques whose Foulborn versions (the <c>MutatedUniqueUnique…</c> rows
    /// 39564–39586) come only from Breach encounters in a Mirage (poewiki: Foulborn unique item, "List of Mirage Foulborn
    /// unique modifiers": "only obtainable from Breach encounters in a Mirage, not from the Genesis Tree").</summary>
    static readonly HashSet<string> MirageFoulbornNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Khatal's Weeping", "Khatal's Geyser", "The Desecrated Chalice", "The Sacred Chalice",
        "Saresh's Darkness", "Solerai's Radiance", "The Bane of Hope", "The Flame of Hope",
    };

    /// <summary><paramref name="count"/> of the unique's paired originals replaced by their Foulborn mods, marked Foulborn;
    /// null when none of its world.db <c>unique_item_foulborn_mods</c> originals is on the item, or when it is one of the
    /// Mirage's Foulborn uniques outside a Mirage's Breach.</summary>
    static Item? Foulborn(Item item, string uniqueName, ModCatalog mods, int count, Random rng, bool mirage = false) =>
        (mirage || !MirageFoulbornNames.Contains(uniqueName))
        && MutatedUniqueCatalog.Mutate(item, uniqueName, count, mods, rng) is { } mutated
            ? MarkFoulbornItem is { } mark ? mark(mutated) : mutated
            : null;

    /// <summary>A Foulborn Breach unique: one of the Breach uniques that has a Foulborn version, by its drop weight (any
    /// weight when none has one), with one original replaced; null when none can be made.</summary>
    internal static Item? FoulbornBreachUnique(Player player, int level, Random rng) =>
        FoulbornUniqueOf(BreachSpecialUniqueNames, player, level, rng, mirage: false);

    /// <summary>One of the Mirage's Foulborn Afarud and Restored Maraketh uniques, by drop weight; null when none can be
    /// made.</summary>
    internal static Item? MirageFoulbornUnique(Player player, int level, Random rng) =>
        FoulbornUniqueOf(MirageFoulbornNames, player, level, rng, mirage: true);

    /// <summary>The chance a completed Breach in a Mirage drops a Foulborn Afarud or Restored Maraketh unique (poewiki:
    /// they "can drop after completing Breach encounters"; the chance is not published: our estimate).</summary>
    static readonly LootConstant MirageFoulbornChance = new("breach.mirage_foulborn_chance", 0.25);

    /// <summary>A Mirage's Breach completion reward: by <see cref="MirageFoulbornChance"/>, one Foulborn Afarud or
    /// Restored Maraketh unique on the ground at <paramref name="at"/> for <paramref name="member"/>.</summary>
    internal static async Task DropMirageFoulborn(Player member, BreachAtlas atlas, (int X, int Y) at, int level, Random rng, string log)
    {
        if (!atlas.FaridunSpecialModifiers || rng.NextDouble() >= MirageFoulbornChance.Value) return;
        if (MirageFoulbornUnique(member, level, rng) is { } unique)
            await BreachTables.DropGroundItem(member, at, unique, log);
    }

    static Item? FoulbornUniqueOf(IEnumerable<string> names, Player player, int level, Random rng, bool mirage)
    {
        var uniques = UniquesFor(player);
        var mods = ItemsFor(player).Mods;
        var pool = names
            .Where(name => MutatedUniqueCatalog.HasFoulborn(name, mods) && uniques.Find(name) is not null)
            .Select(name => (Name: name, Weight: DropsFor(player).UniqueWeight(name))).ToList();
        // A unique without any of its pairs' originals (a mod's overlay can name others) gives none: another takes its place.
        while (pool.Count > 0)
        {
            if (pool.All(p => p.Weight <= 0)) pool = [.. pool.Select(p => (p.Name, Weight: 1.0))];
            double pick = rng.NextDouble() * pool.Sum(p => Math.Max(0, p.Weight));
            string chosen = pool[^1].Name;
            foreach (var (name, weight) in pool)
            {
                if (pick < Math.Max(0, weight)) { chosen = name; break; }
                pick -= Math.Max(0, weight);
            }
            if (uniques.Create(chosen, rng) is { } item
                && Foulborn(item with { ItemLevel = (byte)Math.Clamp(level, 1, 100) }, chosen, mods, 1, rng, mirage) is { } foulborn)
                return foulborn;
            pool.RemoveAll(p => p.Name == chosen);
        }
        return null;
    }

    // Loaded static tables.
    static Dictionary<ushort, TreeNode> NodesByGraphId = [];
    static Dictionary<int, TreeNode> NodesByRow = [];
    static Dictionary<int, ushort> StartNodeBySubTree = [];
    static Dictionary<int, ushort> WombNodeBySubTree = [];
    static Dictionary<ushort, int> SubTreeByWombNode = [];
    static Dictionary<int, FruitDefinition> FruitBySubTree = [];
    static Dictionary<uint, FruitDefinition> FruitByHash = [];
    static Dictionary<ushort, HashSet<ushort>> Adjacency = [];
    static Dictionary<ushort, int> PassiveUnlockThresholds = [];
    // Retail 3.29.1+ Genesis Tree sub-tree point caps (BrequelPassiveSubTrees has no MaxPoints column in client.db):
    // Equipment 16 (39 point-costing PSG nodes), Currency 7 (11), Uniques 13 (40), Misc 3 (8) — 39 points total.
    // Verified against PoE Wiki ("The Genesis Tree", 3.29.0/3.29.1 patch history: 3.29.0 reduced Equipment 20->16 and
    // briefly bugged Strange Limb/Foul Hand to -1 Unique each; 3.29.1 restored Uniques to 13) and client.db
    // BrequelFruitQuests (300..30,000 Hiveblood) + BaseItemTypes rows 1629..1638 (BodyPart1..10).
    static readonly int[] DefaultSubTreeMaxPoints = [16, 7, 13, 3];
    static int[] SubTreeMaxPoints = [.. DefaultSubTreeMaxPoints];

    // Per-source retail 3.29.1+ point awards by sub-tree (Equipment, Currency, Uniques, Misc), summing to [16, 7, 13, 3]:
    // - Into the Breach tutorial (ChayulaNPCTutorialCompleted, LQF 1586): 0 standalone points (Horned Skull turned in
    //   during the tutorial grants (1, 1, 0, 0), and Fertilising #1 grants (2, 0, 0, 0)).
    // - BodyPart1..10 turn-ins (Gifts for the Genesis Tree, LQF 1601..1610): subtotal [8, 5, 8, 2] = 23 points.
    // - BrequelFruitQuests#1..7 (Fertilising the Genesis Tree, LQF 1587..1593): subtotal [8, 2, 5, 1] = 16 points.
    static readonly (int Eq, int Cur, int Uni, int Misc)[] BodyPartPoints =
    [
        (1, 1, 0, 0), // BodyPart1  - Horned Skull
        (1, 0, 2, 0), // BodyPart2  - Clasped Skull
        (1, 2, 0, 0), // BodyPart3  - Handmouth
        (1, 0, 2, 0), // BodyPart4  - Claw Bramble
        (1, 1, 0, 0), // BodyPart5  - Severed Limb
        (0, 0, 2, 0), // BodyPart6  - Strange Limb
        (0, 0, 2, 0), // BodyPart7  - Foul Hand
        (1, 0, 0, 1), // BodyPart8  - The Head of Vruun
        (1, 0, 0, 1), // BodyPart9  - Breachlord Limbs
        (1, 1, 0, 0), // BodyPart10 - Spiked Limb
    ];
    static readonly (int Eq, int Cur, int Uni, int Misc)[] FruitQuestPoints =
    [
        (2, 0, 0, 0), // BrequelFruitQuests#1 (300 Hiveblood)
        (1, 0, 2, 0), // BrequelFruitQuests#2 (1,000 Hiveblood)
        (1, 1, 0, 0), // BrequelFruitQuests#3 (3,000 Hiveblood)
        (1, 0, 2, 0), // BrequelFruitQuests#4 (6,000 Hiveblood)
        (1, 1, 0, 0), // BrequelFruitQuests#5 (12,000 Hiveblood)
        (1, 0, 0, 1), // BrequelFruitQuests#6 (18,000 Hiveblood)
        (1, 0, 1, 0), // BrequelFruitQuests#7 (30,000 Hiveblood)
    ];

    const int MaxHookSubTreeCap = 10_000;

    /// <summary>Maximum allocatable point cap per sub-tree (<c>[16, 7, 13, 3]</c>), as <see cref="PointsHook"/> changes it.</summary>
    public static IReadOnlyList<int> SubTreeCaps
    {
        get
        {
            if (Volatile.Read(ref _pointsHook) is not { } hook) return SubTreeMaxPoints;
            var caps = new int[SubTreeCount];
            for (int sub = 0; sub < SubTreeCount; sub++)
            {
                int cap = SubTreeMaxPoints[sub];
                try { cap = Math.Clamp(hook(sub, 0, cap).Cap, 0, MaxHookSubTreeCap); }
                catch (Exception ex) { Console.WriteLine($"[events] BreachGenesisTree.PointsHook failed for sub-tree {sub}: {ex.Message}"); }
                caps[sub] = cap;
            }
            return caps;
        }
    }

    // ---- Mod hooks: a mod sets them when it loads and puts null back when it unloads ----

    static Func<TreeNode, IReadOnlyList<(uint StatKey, int Value)>?>? _nodeStatsHook;
    static Func<int, int, int, (int Earned, int Cap)>? _pointsHook;

    /// <summary>The stats an allocated node gives when a Wombgift grows (its <c>PassiveSkills</c> stats by default):
    /// a mod returns other stats, or null for the node's own. The client still shows its own node text.</summary>
    public static Func<TreeNode, IReadOnlyList<(uint StatKey, int Value)>?>? NodeStatsHook
    {
        get => Volatile.Read(ref _nodeStatsHook);
        set => Volatile.Write(ref _nodeStatsHook, value);
    }

    /// <summary>A sub-tree's points: the sub-tree, the points its quests and gifts have earned (before the cap) and its
    /// cap (<c>[16, 7, 13, 3]</c>). A mod returns the points earned and the cap; the earned points are clamped to it.</summary>
    public static Func<int, int, int, (int Earned, int Cap)>? PointsHook
    {
        get => Volatile.Read(ref _pointsHook);
        set => Volatile.Write(ref _pointsHook, value);
    }

    static IReadOnlyList<(uint StatKey, int Value)> StatsOf(TreeNode node)
    {
        if (Volatile.Read(ref _nodeStatsHook) is not { } hook) return node.Stats;
        try { return hook(node) ?? node.Stats; }
        catch (Exception ex)
        {
            Console.WriteLine($"[events] BreachGenesisTree.NodeStatsHook failed for {node.Id}: {ex.Message}");
            return node.Stats;
        }
    }

    /// <summary>Loads all Genesis Tree tables (<c>BrequelPassiveSubTrees</c>, <c>BrequelTreeSlots</c>,
    /// <c>BrequelFruitTypes</c>, <c>BrequelTreePassiveUnlocks</c>, <c>PassiveSkills</c>, and
    /// <c>ChayulaTreePassiveSkillGraph</c>) from <c>client.db</c>.</summary>
    public static void LoadGameData()
    {
        var nodesByGid = new Dictionary<ushort, TreeNode>();
        var nodesByRow = new Dictionary<int, TreeNode>();
        var starts = new Dictionary<int, ushort>();
        var wombs = new Dictionary<int, ushort>();
        var wombToSub = new Dictionary<ushort, int>();

        foreach (var r in ClientTables.TableOrEmpty("PassiveSkills"))
        {
            if (r.IntOrNull("BrequelSubTree") is not int subTree) continue;
            int rawGid = r.IntOrNull("PassiveSkillGraphId") ?? 0;
            if (rawGid is <= 0 or > ushort.MaxValue) continue;
            ushort gid = (ushort)rawGid;

            var statRows = r.Ints("Stats");
            var stats = new List<(uint, int)>(statRows.Length);
            for (int i = 0; i < statRows.Length && i < 5; i++)
                stats.Add(((uint)statRows[i] + 1, r.IntOrNull($"Stat{i + 1}Value") ?? 0));

            bool isStart = r.BoolOrNull("IsBrequelStartingNode") == true;
            bool isWomb = r.BoolOrNull("IsBrequelWomb") == true;
            var node = new TreeNode(
                Row: r.Index,
                GraphId: gid,
                Id: r.TextOrNull("Id") ?? "",
                Name: r.TextOrNull("Name") ?? "",
                SubTree: subTree,
                IsStart: isStart,
                IsWomb: isWomb,
                IsMultipleChoice: r.BoolOrNull("IsMultipleChoice") == true,
                IsMultipleChoiceOption: r.BoolOrNull("IsMultipleChoiceOption") == true,
                IsNotable: r.BoolOrNull("IsNotable") == true,
                IsKeystone: r.BoolOrNull("IsKeystone") == true,
                Stats: stats);

            nodesByGid[gid] = node;
            nodesByRow[r.Index] = node;
            if (isStart) starts[subTree] = gid;
            if (isWomb) { wombs[subTree] = gid; wombToSub[gid] = subTree; }
        }

        // Cross-check BrequelTreeSlots for authoritative womb mapping.
        foreach (var r in ClientTables.TableOrEmpty("BrequelTreeSlots"))
        {
            if (r.IntOrNull("PassiveSkill") is int psRow && r.IntOrNull("BrequelSubTree") is int sub
                && nodesByRow.TryGetValue(psRow, out var n))
            {
                wombs[sub] = n.GraphId;
                wombToSub[n.GraphId] = sub;
            }
        }

        // BrequelPassiveSubTrees has no MaxPoints column in 3.29.3c/d; keep the retail [16, 7, 13, 3] caps unless present.
        int[] maxPoints = [.. DefaultSubTreeMaxPoints];
        foreach (var r in ClientTables.TableOrEmpty("BrequelPassiveSubTrees"))
        {
            if (r.Index is >= 0 and < SubTreeCount && r.IntOrNull("MaxPoints") is int mp and > 0)
                maxPoints[r.Index] = mp;
        }

        // BrequelFruitTypes -> base Hiveblood cost & BaseItemTypes mapping.
        var bases = ClientTables.TableOrEmpty("BaseItemTypes");
        var fruitBySub = new Dictionary<int, FruitDefinition>();
        var fruitByHash = new Dictionary<uint, FruitDefinition>();
        foreach (var r in ClientTables.TableOrEmpty("BrequelFruitTypes"))
        {
            if (r.IntOrNull("BaseItemType") is not int baseRow || baseRow < 0 || baseRow >= bases.Count) continue;
            if (bases[baseRow].TextOrNull("Id") is not { Length: > 0 } id) continue;
            int sub = r.IntOrNull("Reward") ?? r.Index;
            int baseCost = r.IntOrNull("__col2") ?? 100;
            uint hash = InstanceEntities.ObjectTypeHash(id);
            var def = new FruitDefinition(r.Index, sub, id, hash, baseCost);
            fruitBySub[sub] = def;
            fruitByHash[hash] = def;
        }

        // BrequelTreePassiveUnlocks (optional until @data-framework extracts it into client.db).
        var unlocks = new Dictionary<ushort, int>();
        foreach (var r in ClientTables.TableOrEmpty("BrequelTreePassiveUnlocks"))
        {
            if (r.IntOrNull("Passive") is int psRow && nodesByRow.TryGetValue(psRow, out var n))
                unlocks[n.GraphId] = r.IntOrNull("__col2") ?? 0;
        }

        // PSG graph adjacency (ChayulaTreePassiveSkillGraph).
        Dictionary<ushort, HashSet<ushort>> links = [];
        if (PassiveGraphs.Available)
        {
            foreach (string graphName in CandidateGraphNames)
            {
                if (PassiveGraphs.Graph(graphName) is not null)
                {
                    links = PassiveGraphs.Links(graphName);
                    break;
                }
            }
        }

        NodesByGraphId = nodesByGid;
        NodesByRow = nodesByRow;
        StartNodeBySubTree = starts;
        WombNodeBySubTree = wombs;
        SubTreeByWombNode = wombToSub;
        FruitBySubTree = fruitBySub;
        FruitByHash = fruitByHash;
        PassiveUnlockThresholds = unlocks;
        SubTreeMaxPoints = maxPoints;
        Adjacency = links;
    }

    /// <summary>Lookup a Genesis Tree node by its <c>PassiveSkillGraphId</c>.</summary>
    public static TreeNode? FindNode(ushort graphId) => NodesByGraphId.GetValueOrDefault(graphId);

    /// <summary>Lookup a Wombgift fruit definition by its <c>BaseItemTypes</c> hash.</summary>
    public static FruitDefinition? FindFruit(uint typeHash) =>
        FruitByHash.TryGetValue(typeHash, out var def) ? def : null;

    /// <summary>Lookup a Wombgift fruit definition by sub-tree index (0..3).</summary>
    public static FruitDefinition? FindFruitBySubTree(int subTree) =>
        FruitBySubTree.TryGetValue(subTree, out var def) ? def : null;

    // ---- Persisted state ----

    public static SavedTreeState LoadState(Player player)
    {
        string? raw = WorldOf(player).AccountData.Get(StateKey);
        SavedTreeState state;
        if (string.IsNullOrWhiteSpace(raw)) state = new();
        else
        {
            try { state = JsonSerializer.Deserialize<SavedTreeState>(raw, JsonOptions) ?? new(); }
            catch (JsonException) { state = new(); }
        }
        EnsureStartNodes(state);
        return state;
    }

    static bool MutateState(Player player, Func<SavedTreeState, bool> update, out SavedTreeState result)
    {
        SavedTreeState finalState = new();
        bool changed = WorldOf(player).AccountData.Change(StateKey, raw =>
        {
            SavedTreeState state;
            if (string.IsNullOrWhiteSpace(raw)) state = new();
            else
            {
                try { state = JsonSerializer.Deserialize<SavedTreeState>(raw, JsonOptions) ?? new(); }
                catch (JsonException) { state = new(); }
            }
            EnsureStartNodes(state);
            if (!update(state)) return null;
            state.Allocated.Sort();
            finalState = state;
            return JsonSerializer.Serialize(state, JsonOptions);
        });
        result = changed ? finalState : LoadState(player);
        return changed;
    }

    static bool IsImplicitRoot(ushort gid) =>
        StartNodeBySubTree.Values.Contains(gid) || WombNodeBySubTree.Values.Contains(gid);

    static void EnsureStartNodes(SavedTreeState state)
    {
        // Keep only non-root allocated nodes: both the 4 StartNodes (22476, 19625, 42956, 47967) and the 4 Wombs
        // (33919, 41240, 28988, 7411) are implicitly active on the 3.29.3c/d client.
        if (StartNodeBySubTree.Count == 0 && WombNodeBySubTree.Count == 0) return;
        state.Allocated.RemoveAll(IsImplicitRoot);
    }

    // ---- Wire packet builders & handlers (S→C 0x02cf, C→S 0x02d0 / 0x02d1 / 0x02d3) ----

    /// <summary>Builds the binary-verified <c>S→C 0x02cf</c> Genesis Tree state packet:
    /// <c>u16 BE 0x02cf</c>, <c>4 × CompactUInt allowedPoints[0..3]</c> (total earned points per sub-tree; client
    /// <c>0x141ef8440</c> computes <c>available = allowed + free - allocated</c>), <c>u8 pointsOnly</c>, and (when 0)
    /// <c>u16 BE nodeCount</c> + <c>nodeCount × u16 LE allocatedNodeIds</c> sorted ascending (excluding the 4 implicit
    /// starting root nodes).</summary>
    public static byte[] BuildTreeStatePacket(SavedTreeState state, int[] earnedBySubTree, bool pointsOnly = false)
    {
        var w = new LoginWriter().U16(TreeStatePacketId);
        for (int sub = 0; sub < SubTreeCount; sub++)
        {
            // Client 0x02cf handler throws a fatal C++ exception if spent > allowed in any sub-tree (e.g. legacy saves).
            int earned = sub < earnedBySubTree.Length ? Math.Max(0, earnedBySubTree[sub]) : 0;
            int allowed = Math.Max(earned, SpentPointsInSubTree(state, sub));
            InstanceProtocol.CompactUInt(w, (uint)allowed);
        }
        w.U8(pointsOnly ? (byte)1 : (byte)0);
        if (!pointsOnly)
        {
            var sorted = state.Allocated.Where(id => !IsImplicitRoot(id)).Distinct().Order().ToArray();
            w.U16(checked((ushort)sorted.Length));
            Span<byte> le = stackalloc byte[2];
            foreach (ushort id in sorted)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(le, id);
                w.Bytes(le);
            }
        }
        return w.ToArray();
    }

    /// <summary>Enter-area message pair for <c>GameEvents.EnterMessages</c> (<c>S→C 0x02cf</c>).</summary>
    public static (string Log, byte[] Message) EnterMessage(Player player)
    {
        var state = LoadState(player);
        var earned = EarnedPointsBySubTree(player);
        return ($"0x02cf Genesis Tree ({state.Allocated.Count} nodes)", BuildTreeStatePacket(state, earned));
    }

    // The tree's packets count only while its window is open (BreachHub sets it at TreeTree), as DeepwaterLocker does.
    static string? TreeClosed(Player player) => player.ModuleWindow != BreachHub.TreeWindow ? "the Genesis Tree is not open" : null;

    /// <summary>Handles <c>C→S 0x02d0</c> (4 bytes: <c>u16 BE 0x02d0, u16 BE nodeGraphId</c>) allocate request.</summary>
    public static async Task<bool> HandleAllocatePacketAsync(IModuleContext module, Player player, byte[] bytes)
    {
        if (bytes.Length < AllocateRefundPacketLength) return false;
        ushort nodeId = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2, 2));
        string? err = TreeClosed(player) ?? await AllocateNodeAsync(player, nodeId);
        if (err is not null)
        {
            module.Log($"{PlayerOf(player).Character} <= 0x02d0 allocate Genesis Tree node {nodeId}: refused ({err})");
            await SyncStateAsync(player, $"refused allocate {nodeId}");
        }
        else
        {
            module.Log($"{PlayerOf(player).Character} <= 0x02d0 allocated Genesis Tree node {nodeId} ({FindNode(nodeId)?.Name})");
        }
        return true;
    }

    /// <summary>Handles <c>C→S 0x02d1</c> (4 bytes: <c>u16 BE 0x02d1, u16 BE nodeGraphId</c>) refund request.</summary>
    public static async Task<bool> HandleRefundPacketAsync(IModuleContext module, Player player, byte[] bytes)
    {
        if (bytes.Length < AllocateRefundPacketLength) return false;
        ushort nodeId = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2, 2));
        string? err = TreeClosed(player) ?? await RefundNodeAsync(player, nodeId);
        if (err is not null)
        {
            module.Log($"{PlayerOf(player).Character} <= 0x02d1 refund Genesis Tree node {nodeId}: refused ({err})");
            await SyncStateAsync(player, $"refused refund {nodeId}");
        }
        else
        {
            module.Log($"{PlayerOf(player).Character} <= 0x02d1 refunded Genesis Tree node {nodeId} ({FindNode(nodeId)?.Name})");
        }
        return true;
    }

    /// <summary>Handles <c>C→S 0x02d3</c> (10 bytes: <c>u16 BE 0x02d3, u32 BE inventoryId, u32 BE itemId</c>):
    /// fertilises &amp; harvests a Wombgift directly from <c>MainInventory1</c>, <c>ExpandedInventory</c>, or
    /// <c>BrequelStorage1</c> (matching 3.29.3c client UI flow where womb selection is client-side).</summary>
    public static async Task<bool> HandleFertilisePacketAsync(IModuleContext module, Player player, byte[] bytes)
    {
        if (bytes.Length < FertilisePacketLength) return false;
        uint inventoryId = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2, 4));
        uint itemId = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6, 4));

        var (err, rewards) = TreeClosed(player) is { } closed ? (closed, []) : await FertiliseFromInventoryAsync(player, inventoryId, itemId);
        if (err is not null)
        {
            module.Log($"{PlayerOf(player).Character} <= 0x02d3 fertilise Wombgift inv={inventoryId} item={itemId}: refused ({err})");
            await BreachHiveblood.SyncAsync(player, "fertilise refused");
        }
        else
        {
            module.Log($"{PlayerOf(player).Character} <= 0x02d3 fertilised Wombgift inv={inventoryId} item={itemId}: birthed {rewards.Count} reward(s)");
        }
        return true;
    }

    const uint BreachAffinity = 1u << 16;

    // A Breach tab's hidden Wombgift pages belong to the visible tab: their storage is accepted when the visible
    // Breach tab carries the Breach affinity. Other hidden children never feed the tree.
    static bool BreachAffinityOwns(AccountStash stash, int tab, out int owner)
    {
        owner = stash.TabType(tab) == StashRules.Breach ? stash.UniqueParent(tab) : tab;
        return (stash.AffinitiesOfTab(owner) & BreachAffinity) != 0;
    }

    /// <summary>Whether <paramref name="tab"/> is a stash tab (or hidden Breach page) the Genesis Tree's Wombgift
    /// picker may load: a visible personal tab carrying the Breach affinity, or a hidden page of a Breach-affinity
    /// Breach tab.</summary>
    internal static bool IsTreeStashTab(Player player, int tab)
    {
        var stash = PersonalStashOf(player);
        if (tab < 0 || tab >= stash.Count) return false;
        int owner = stash.TabType(tab) == StashRules.Breach ? stash.UniqueParent(tab) : tab;
        return (stash.AffinitiesOfTab(owner) & BreachAffinity) != 0;
    }

    internal static async Task SyncAffinityTabsAsync(Player player)
    {
        var stash = PersonalStashOf(player);
        var net = PlayerOf(player);
        foreach (var tab in stash.Records(null).Where(t => !t.Hidden && t.HiddenKey == 0 && (t.Affinities & BreachAffinity) != 0))
        {
            if (MarkTabSent(player, stash, tab.Index))
            {
                var (slot, items) = stash.Inventory(tab.Index);
                ulong? tabKey = stash.SubTabKey(tab.Index) is var key and not 0 ? key : null;
                await net.Send(InstanceInventories.AddInventory(stash.InventoryOf(tab.Index), slot, 0, items,
                        flags: (byte)(slot.Flags | InstanceInventories.FlagAccount), subTabKey: tabKey),
                    $"0x00c0 Genesis Tree Breach affinity tab {tab.Index}");
            }
            await net.Send(InstanceStash.TabLoaded((ushort)tab.Index, stash.InventoryOf(tab.Index)),
                $"0x00c8 Genesis Tree Breach affinity tab {tab.Index} loaded");
            // A Breach tab's Wombgifts live on its hidden sub-stash pages (AccountStash.Breach): give the tree's
            // Wombgift picker those page inventories and their loaded marks, just as opening the tab in the stash does.
            if (stash.TabType(tab.Index) != StashRules.Breach) continue;
            foreach (int child in stash.UniqueChildren(tab.Index))
            {
                if (MarkTabSent(player, stash, child))
                {
                    var (slot, items) = stash.Inventory(child);
                    ulong? pageKey = stash.SubTabKey(child) is var key and not 0 ? key : null;
                    await net.Send(InstanceInventories.AddInventory(stash.InventoryOf(child), slot, 0, items,
                            flags: (byte)(slot.Flags | InstanceInventories.FlagAccount), subTabKey: pageKey),
                        $"0x00c0 Genesis Tree Breach page {child}: {items.Count} item(s)");
                }
                await net.Send(InstanceStash.TabLoaded((ushort)child, stash.InventoryOf(child)),
                    $"0x00c8 Genesis Tree Breach page {child} loaded");
            }
        }
        await net.Send(InstanceStash.TabList(stash.Records(null, SnapshotTabsSent(player, stash))),
            "0x0136 Genesis Tree stash tab affinities");
    }

    /// <summary>Validates, pays Hiveblood, consumes the Wombgift in <paramref name="inventoryId"/>, evaluates all
    /// Genesis Tree stats, and spawns the grown reward item(s) at the Genesis Tree.</summary>
    public static async Task<(string? Error, IReadOnlyList<Item> Rewards)> FertiliseFromInventoryAsync(
        Player player, uint inventoryId, uint itemId, Random? rng = null)
    {
        rng ??= Random.Shared;
        byte row = PlayerInventories.Row(inventoryId) ?? byte.MaxValue;
        var stash = row == byte.MaxValue ? PersonalStashOf(player) : null;
        int? stashTab = stash?.TabOf(inventoryId);
        IReadOnlyList<InventoryItem> source;
        var items = ItemsOf(player);
        bool fromSharedLocker = row == BreachLocker.LockerRow;
        if (stashTab is int tab && stash is not null && BreachAffinityOwns(stash, tab, out _))
            source = stash.Inventory(tab).Items;
        else if (fromSharedLocker)
            source = BreachLocker.Items(player);
        else if (row is PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)
            source = items.Items(row);
        else
            return ($"inventory {inventoryId} cannot feed the Genesis Tree", []);
        var invItem = source.FirstOrDefault(i => i.Id == itemId);
        if (invItem is null)
            return ($"Wombgift {itemId} not found in inventory {inventoryId}", []);
        if (FindFruit(invItem.Item.TypeHash) is not { } fruit)
            return ("item is not a Wombgift", []);

        var state = LoadState(player);
        if (!WombNodeBySubTree.ContainsKey(fruit.SubTree))
            return ($"no womb node configured for sub-tree {fruit.SubTree}", []);

        int level = ReadFruitLevel?.Invoke(invItem.Item) ?? invItem.Item.ItemLevel;
        int cost = RequiredHivebloodFor(fruit, level);
        if (BreachHiveblood.Balance(player) < cost)
            return ($"insufficient Hiveblood (need {cost}, have {BreachHiveblood.Balance(player)})", []);

        string spendReason = $"fertilise {fruit.BaseItemId}";
        int lifetimeSpent = 0;
        string? sourceKind;
        uint expectedId = invItem.Id, expectedType = invItem.Item.TypeHash;
        byte expectedX = invItem.X, expectedY = invItem.Y;
        bool SameFruit(InventoryItem current) =>
            current.Id == expectedId && current.X == expectedX && current.Y == expectedY
            && current.Item.TypeHash == expectedType
            && (ReadFruitLevel?.Invoke(current.Item) ?? current.Item.ItemLevel) == level;
        if (stash is not null && stashTab is int sourceTab)
        {
            bool page = stash.UniqueParent(sourceTab) != sourceTab;
            var taken = Saves.Atomically(() =>
            {
                if (!BreachAffinityOwns(stash, sourceTab, out _)) return null;
                bool Accepted(string pageName, InventoryItem current) =>
                    SameFruit(current) && BreachAffinityOwns(stash, sourceTab, out _);
                var item = page
                    ? stash.TakeBreachPageMatching(sourceTab, itemId, Accepted)
                    : stash.TakeMatching(sourceTab, itemId, Accepted);
                if (item is null) return null;
                // Re-check affinity and coordinate the Hiveblood debit with this exact removal in the same transaction.
                if (!BreachAffinityOwns(stash, sourceTab, out _)
                    || !BreachHiveblood.TryDebit(player, cost, countTowardTreeQuests: true, out lifetimeSpent))
                {
                    stash.RestoreItem(sourceTab, item);
                    return null;
                }
                return item;
            });
            if (taken is null)
                return ("Wombgift moved, stash affinity changed, or insufficient Hiveblood", []);
            sourceKind = "stash";
        }
        else
        {
            InventoryItem? removed = null, toRestore = null;
            Saves.Atomically(() =>
            {
                var candidate = fromSharedLocker
                    ? BreachLocker.TryConsumeSharedWombgift(player, itemId, SameFruit)
                    : items.RemoveMatching(row, itemId, SameFruit);
                if (candidate is null) return;
                if (!BreachHiveblood.TryDebit(player, cost, countTowardTreeQuests: true, out lifetimeSpent))
                {
                    if (fromSharedLocker) toRestore = candidate;
                    else items.Put(row, candidate);
                    return;
                }
                removed = candidate;
            });
            if (removed is null)
            {
                if (toRestore is not null && fromSharedLocker)
                    await TryNotifyAsync(() => BreachLocker.RestoreSharedWombgiftAsync(player, toRestore));
                return ("Wombgift moved before fertilising or insufficient Hiveblood", []);
            }
            sourceKind = fromSharedLocker ? "locker" : "inventory";
        }

        // Everything below is authoritative gameplay state: roll and commit rewards before any network output, so a
        // failed send cannot strand the already-spent Wombgift/Hiveblood without its reward.
        var stats = CollectSubTreeStats(state, fruit.SubTree);
        var goldGrant = new GoldGrant();
        var rewards = RollRewardsCore(player, fruit.SubTree, Math.Clamp(level, 1, 86), stats, rng, goldGrant);

        int harvested = 0;
        MutateState(player, s => { harvested = ++s.TotalHarvested; return true; }, out _);

        bool inMonastery = PlayerOf(player).AreaId == BreachHub.HubAreaId;
        await DeliverRewardsAsync(player, rewards, dropAtTree: inMonastery, goldGrant);

        await TryNotifyAsync(() => BreachHiveblood.SyncSpendAsync(player, lifetimeSpent, countTowardTreeQuests: true, spendReason));
        if (sourceKind == "stash" && stash is not null && stashTab is int notifyTab)
            await TryNotifyAsync(() => PlayerOf(player).Send(
                InstanceItems.InventoryChange(inventoryId, stash.NextRevision(notifyTab), [itemId], []),
                $"0x00bf inventory {inventoryId}: consumed Wombgift {itemId} on Genesis Tree"));
        else if (sourceKind == "locker")
            await TryNotifyAsync(() => BreachLocker.BroadcastLockerChangeAsync(player, [itemId], [],
                $"0x00bf inventory {inventoryId}: consumed Wombgift {itemId} on Genesis Tree"));
        else if (sourceKind == "inventory")
            await TryNotifyAsync(() => PlayerOf(player).Send(
                InstanceItems.InventoryChange(inventoryId, items.NextRevision(row), [itemId], []),
                $"0x00bf inventory {inventoryId}: consumed Wombgift {itemId} on Genesis Tree"));
        if (inMonastery)
            await TryNotifyAsync(() => BreachHub.NotifyFruitGrownAsync(player, harvested));

        if (!player.Character.LeagueQuestFlags.Contains(BreachHub.LqfFirstFruitGrown))
            await TryNotifyAsync(() => SetLeagueQuestFlags(player, [BreachHub.LqfFirstFruitGrown]));
        return (null, rewards);
    }

    static async Task TryNotifyAsync(Func<Task> send)
    {
        try { await send(); }
        catch (Exception e)
        {
            Console.WriteLine($"[breach] Genesis Tree notification failed: {e.Message}");
        }
    }

    // ---- Point budget & unlock rules ----

    /// <summary>Computes earned Genesis Tree skill points per sub-tree (0..3) from quest progression:
    /// <c>BodyPart1..10</c> turn-ins (<c>[8, 5, 8, 2]</c>) and <c>BrequelFruitQuests</c> Hiveblood milestones 1..7
    /// (<c>[8, 2, 5, 1]</c>), summing cleanly to the retail 3.29.1+ caps <c>[16, 7, 13, 3]</c>.</summary>
    public static int[] EarnedPointsBySubTree(Player player) =>
        EarnedPointsForFlags(player.Character.LeagueQuestFlags);

    /// <summary>Pure helper computing earned points per sub-tree from a character's <c>LeagueQuestFlags</c>.</summary>
    public static int[] EarnedPointsForFlags(IReadOnlySet<int> leagueQuestFlags)
    {
        int[] points = new int[SubTreeCount];
        static void Add(int[] dst, (int Eq, int Cur, int Uni, int Misc) delta)
        {
            dst[SubTreeEquipment] += delta.Eq;
            dst[SubTreeCurrency] += delta.Cur;
            dst[SubTreeUniques] += delta.Uni;
            dst[SubTreeMisc] += delta.Misc;
        }

        for (int i = 0; i < BodyPartPoints.Length; i++)
            if (leagueQuestFlags.Contains(BreachHub.LqfTurnInBodyPartFirst + i))
                Add(points, BodyPartPoints[i]);
        for (int i = 0; i < FruitQuestPoints.Length; i++)
            if (leagueQuestFlags.Contains(BreachHub.LqfTreeJuicedTurnedInFirst + i))
                Add(points, FruitQuestPoints[i]);

        var hook = Volatile.Read(ref _pointsHook);
        for (int sub = 0; sub < SubTreeCount; sub++)
        {
            int earned = points[sub], cap = SubTreeMaxPoints[sub];
            if (hook is not null)
            {
                try { (earned, cap) = hook(sub, earned, cap); }
                catch (Exception ex) { Console.WriteLine($"[events] BreachGenesisTree.PointsHook failed for sub-tree {sub}: {ex.Message}"); }
            }
            points[sub] = Math.Clamp(earned, 0, Math.Clamp(cap, 0, MaxHookSubTreeCap));
        }
        return points;
    }

    /// <summary>How many point-costing passives are currently spent in <paramref name="subTree"/>. Matches the client's
    /// <c>BrequelTreePassives</c> (<c>0x141ef8440</c>): starting nodes, womb nodes, and Devoted/Forsaken
    /// <c>IsMultipleChoiceOption</c> nodes are free.</summary>
    public static int SpentPointsInSubTree(SavedTreeState state, int subTree)
    {
        int spent = 0;
        HashSet<ushort>? seen = null;
        foreach (ushort gid in state.Allocated)
        {
            if (seen is not null ? !seen.Add(gid) : state.Allocated.Count > 1 && !(seen = [gid]).Contains(gid)) continue;
            if (NodesByGraphId.TryGetValue(gid, out var node)
                && node.SubTree == subTree
                && !node.IsStart && !node.IsWomb && !node.IsMultipleChoiceOption)
                spent++;
        }
        return spent;
    }

    static readonly (string One, string Many)[] ReceivedPointStrings =
    [
        ("ReceivedBrequelTreeEquipmentPassivePoint1", "ReceivedBrequelTreeEquipmentPassivePointsN"),
        ("ReceivedBrequelTreeCurrencyPassivePoint1", "ReceivedBrequelTreeCurrencyPassivePointsN"),
        ("ReceivedBrequelTreeUniqueItemPassivePoint1", "ReceivedBrequelTreeUniqueItemPassivePointsN"),
        ("ReceivedBrequelTreeMiscPassivePoint1", "ReceivedBrequelTreeMiscPassivePointsN"),
    ];

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, int[]> LastEarnedPoints = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, SemaphoreSlim> MilestoneGates = new();

    internal static void Clear()
    {
        LastEarnedPoints.Clear();
        MilestoneGates.Clear();
    }

    /// <summary>Called when Ailith completes a Hiveblood or Body Part quest milestone.</summary>
    public static async Task GrantMilestonePointsAsync(IModuleContext module, Player player, string reason)
    {
        if (HardcoreProgressBlocked(player)) return;
        var gate = MilestoneGates.GetValue(player, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (HardcoreProgressBlocked(player) || player.Closed || player.LeavingArea) return;
            bool hasPrevious = LastEarnedPoints.TryGetValue(player, out var previous);
            var earned = EarnedPointsBySubTree(player);
            await SendStateAsync(player, earned, reason);
            if (hasPrevious && previous is not null)
            {
                for (int sub = 0; sub < Math.Min(SubTreeCount, ReceivedPointStrings.Length); sub++)
                {
                    int delta = earned[sub] - (sub < previous.Length ? previous[sub] : 0);
                    if (delta <= 0) continue;
                    var (one, many) = ReceivedPointStrings[sub];
                    if (delta == 1)
                        await BreachTables.SendClientStringNoticeAsync(player, one);
                    else
                        await BreachTables.SendClientStringNoticeAsync(player, many, numericArgs: [(0, delta)]);
                }
            }
            module.Log($"{PlayerOf(player).Character}: Genesis Tree milestone ({reason})");
        }
        finally { gate.Release(); }
    }

    /// <summary>Syncs the Genesis Tree allocation and sub-tree points to the client via <c>S→C 0x02cf</c>.</summary>
    public static async Task SyncStateAsync(Player player, string reason = "sync")
    {
        var gate = MilestoneGates.GetValue(player, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea) return;
            await SendStateAsync(player, EarnedPointsBySubTree(player), reason);
        }
        finally { gate.Release(); }
    }

    static async Task SendStateAsync(Player player, int[] earned, string reason)
    {
        var state = LoadState(player);
        await PlayerOf(player).Send(
            BuildTreeStatePacket(state, earned),
            $"0x02cf Genesis Tree ({state.Allocated.Count} nodes, {reason})");
        LastEarnedPoints.AddOrUpdate(player, earned);
    }

    // ---- Node allocation & refund validation ----

    /// <summary>Validates and allocates <paramref name="graphId"/> on the Genesis Tree. Returns <see langword="null"/>
    /// on success or a human-readable refusal reason.</summary>
    public static async Task<string?> AllocateNodeAsync(Player player, ushort graphId)
    {
        if (!NodesByGraphId.TryGetValue(graphId, out var node))
            return $"unknown Genesis Tree node {graphId}";
        if (node.IsStart || node.IsWomb)
            return "starting and womb nodes are always active";

        int[] earned = EarnedPointsBySubTree(player);
        int totalProgress = BreachHub.CountTurnedInBodyParts(player) + BreachHub.CountTurnedInFruitQuests(player);
        if (PassiveUnlockThresholds.TryGetValue(graphId, out int requiredUnlock) && totalProgress < requiredUnlock)
            return $"node {node.Name} requires Genesis Tree progression {requiredUnlock}";

        string? refusal = null;
        bool changed = MutateState(player, state =>
        {
            if (state.Allocated.Contains(graphId))
            {
                refusal = "node already allocated";
                return false;
            }
            if (!node.IsMultipleChoiceOption && SpentPointsInSubTree(state, node.SubTree) >= earned[node.SubTree])
            {
                refusal = $"no available points in sub-tree {node.SubTree}";
                return false;
            }

            var allocatedSet = state.Allocated.ToHashSet();
            if (StartNodeBySubTree.TryGetValue(node.SubTree, out ushort startRoot))
                allocatedSet.Add(startRoot);
            if (WombNodeBySubTree.TryGetValue(node.SubTree, out ushort wombRoot))
                allocatedSet.Add(wombRoot);

            // Connectivity against ChayulaTreePassiveSkillGraph (graph "brequel") when extracted.
            if (Adjacency.Count > 0)
            {
                if (!Adjacency.TryGetValue(graphId, out var neighbors) || !neighbors.Any(allocatedSet.Contains))
                {
                    refusal = $"node {graphId} is not adjacent to an allocated node";
                    return false;
                }

                // MultipleChoiceOption rule: if this node is an option of a MultipleChoice parent, only one option
                // may be allocated per MultipleChoice parent at a time.
                if (node.IsMultipleChoiceOption)
                {
                    foreach (ushort parent in neighbors)
                    {
                        if (NodesByGraphId.TryGetValue(parent, out var pNode) && pNode.IsMultipleChoice
                            && Adjacency.TryGetValue(parent, out var siblings))
                        {
                            foreach (ushort sib in siblings)
                                if (sib != graphId && allocatedSet.Contains(sib)
                                    && NodesByGraphId.TryGetValue(sib, out var sNode) && sNode.IsMultipleChoiceOption)
                                {
                                    refusal = $"another option is already chosen on {pNode.Name}";
                                    return false;
                                }
                        }
                    }
                }
            }

            state.Allocated.Add(graphId);
            return true;
        }, out _);

        if (!changed) return refusal ?? "allocation failed";
        await SyncStateAsync(player, $"allocate node {graphId} ({node.Name})");
        return null;
    }

    /// <summary>Validates and refunds <paramref name="graphId"/> from the Genesis Tree, checking graph connectivity
    /// and refusing to refund a womb node while a Wombgift is planted in it. Returns <see langword="null"/> on success
    /// or a refusal reason.</summary>
    public static async Task<string?> RefundNodeAsync(Player player, ushort graphId)
    {
        if (!NodesByGraphId.TryGetValue(graphId, out var node))
            return $"unknown Genesis Tree node {graphId}";
        if (node.IsStart || node.IsWomb)
            return "cannot refund a starting or womb node";

        string? refusal = null;
        bool changed = MutateState(player, state =>
        {
            if (!state.Allocated.Contains(graphId))
            {
                refusal = "node is not allocated";
                return false;
            }

            // Verify every remaining allocated node in this sub-tree stays reachable from its implicit start/womb roots.
            if (Adjacency.Count > 0)
            {
                var remaining = state.Allocated
                    .Where(id => id != graphId && NodesByGraphId.TryGetValue(id, out var n) && n.SubTree == node.SubTree)
                    .ToHashSet();
                var visited = new HashSet<ushort>();
                var queue = new Queue<ushort>();
                if (StartNodeBySubTree.TryGetValue(node.SubTree, out ushort start)) queue.Enqueue(start);
                if (WombNodeBySubTree.TryGetValue(node.SubTree, out ushort womb)) queue.Enqueue(womb);
                while (queue.Count > 0)
                {
                    ushort cur = queue.Dequeue();
                    if (!Adjacency.TryGetValue(cur, out var adj)) continue;
                    foreach (ushort next in adj)
                        if (remaining.Contains(next) && visited.Add(next))
                            queue.Enqueue(next);
                }
                if (visited.Count < remaining.Count)
                {
                    refusal = "refunding this node would disconnect allocated passives";
                    return false;
                }
            }

            state.Allocated.Remove(graphId);
            return true;
        }, out _);

        if (!changed) return refusal ?? "refund failed";
        await SyncStateAsync(player, $"refund node {graphId} ({node.Name})");
        return null;
    }

    /// <summary>Aggregates all passive stat totals for a single sub-tree (0..3) from the player's allocated Genesis
    /// Tree nodes.</summary>
    public static Dictionary<uint, int> CollectSubTreeStats(SavedTreeState state, int subTree)
    {
        var stats = new Dictionary<uint, int>();
        foreach (ushort gid in state.Allocated)
        {
            if (!NodesByGraphId.TryGetValue(gid, out var node) || node.SubTree != subTree) continue;
            foreach (var (key, value) in StatsOf(node))
                stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
        }
        return stats;
    }

    // ---- Wombgift drop factory ----

    /// <summary>Computes the exact 3.29.3c client Hiveblood cost (<c>0x1424ad630</c>
    /// <c>BrequelFruit::GetHivebloodCost</c>):
    /// <c>(uint)((ulong)BrequelItemResourceValues[level].GraftbloodStorage * BrequelFruitTypes[type].__col2 / 100)</c>.</summary>
    public static int RequiredHivebloodFor(FruitDefinition fruit, int areaLevel)
    {
        ulong storage = (ulong)Math.Max(1, BreachHiveblood.ResourceValueForLevel(areaLevel));
        ulong mult = (ulong)Math.Max(1, fruit.BaseHivebloodCost);
        return (int)(storage * mult / 100UL);
    }

    /// <summary>Creates a Wombgift item for <paramref name="fruitTypeId"/> (either full <c>BaseItemTypes</c> Id such as
    /// <c>"Metadata/Items/Chayula/EquipmentFruit"</c> or short name <c>"EquipmentFruit"</c>) at
    /// <paramref name="areaLevel"/>. Intended for <c>@breach-world</c> drops and Misc Parthenogenesis rewards.</summary>
    public static Item? CreateWombgift(Player player, string fruitTypeId, int areaLevel, Random rng)
    {
        string fullId = fruitTypeId.Contains('/', StringComparison.Ordinal)
            ? fruitTypeId
            : $"Metadata/Items/Chayula/{fruitTypeId}";

        var catalog = ItemsFor(player);
        if (catalog.ById(fullId) is not { } baseType) return null;
        if (!baseType.Supported || baseType.DropLevel > areaLevel) return null;

        byte ilvl = (byte)Math.Clamp(areaLevel, 1, 100);
        var item = ItemCatalog.Create(baseType, random: rng) with { ItemLevel = ilvl };
        if (AttachFruitComponent is { } attach)
            item = attach(item, ilvl);
        return item;
    }

    internal static void VendorWombgifts(VendorRecipeContext context)
    {
        var fruits = FruitByHash;
        var offered = context.Offered.Where(entry => context.Remaining(entry.Id) > 0 && fruits.ContainsKey(entry.Item.TypeHash)).ToArray();
        if (offered.Length < 5) return;

        var results = fruits.Values.Where(fruit => context.Catalog.ByHash(fruit.TypeHash) is { Supported: true })
            .OrderBy(fruit => fruit.Row).ToArray();
        if (results.Length == 0) return;
        foreach (var group in offered.Chunk(5))
        {
            if (group.Length < 5) break;
            var result = results[context.Random.Next(results.Length)];
            int level = group.Min(entry => entry.Item.ItemLevel);
            if (CreateWombgift(context.Player, result.BaseItemId, level, context.Random) is not { } reward
                || !context.TryConsumeAll(group.Select(entry => (entry.Id, 1)))) break;
            context.AddReward(reward, "five Wombgifts for a random Wombgift");
        }
    }

    static async Task DeliverRewardsAsync(Player player, IReadOnlyList<Item> rewards, bool dropAtTree = false, GoldGrant? goldGrant = null)
    {
        if (rewards.Count == 0 && goldGrant is not { Any: true }) return;
        var items = ItemsOf(player);
        var modPlayer = PlayerOf(player);
        var world = WorldOf(player);
        var origin = dropAtTree ? BreachHub.TreeDropOrigin(player) : player.Walk.Position(AreaTime(player));
        var sends = new List<Func<Task>>(rewards.Count + (goldGrant is { Any: true } ? 1 : 0));
        if (goldGrant is { Any: true })
            sends.Add(() => modPlayer.Send(InstanceEntities.Gold(goldGrant.Total),
                $"0x02aa gold: {goldGrant.Total} (Genesis Tree Lavish Wombgift Encrusted Fruit)"));

        // Commit every reward locally first. Presentation packets are best-effort afterwards so a send failure cannot
        // leave a paid Wombgift with only part of its rolled reward delivered.
        foreach (var item in rewards)
        {
            if (dropAtTree && player.Instance is { } treeInstance)
            {
                var spot = world.FindOpenSpot(origin, minRadius: 8, maxRadius: 28) ?? player.Walk.Position(AreaTime(player));
                var worldItem = new WorldItemObject(spot.X, spot.Y, item);
                uint groundId = treeInstance.Ground.Add(worldItem, player, shared: false);
                if (groundId != 0)
                    sends.Add(() => SendGroundItem(player, groundId, worldItem,
                        $"0x02bb Genesis Tree birthed reward 0x{groundId:x}", justDropped: true));
                continue;
            }

            var shape = ShapeOf(item) ?? new(1, 1, "");
            if (items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, ShapeOf) is { } cell)
            {
                var added = items.Add(PlayerInventories.MainInventory, cell.X, cell.Y, item);
                uint inventory = PlayerInventories.InventoryId(PlayerInventories.MainInventory);
                uint revision = items.NextRevision(PlayerInventories.MainInventory);
                sends.Add(() => modPlayer.Send(
                    InstanceItems.InventoryChange(inventory, revision, [], [added]),
                    $"0x00bf Genesis Tree reward item {added.Id} at ({added.X}, {added.Y})"));
            }
            else if (player.Instance is { } instance)
            {
                var spot = world.FindOpenSpot(origin, minRadius: 2, maxRadius: 20) ?? origin;
                var worldItem = new WorldItemObject(spot.X, spot.Y, item);
                uint groundId = instance.Ground.Add(worldItem, player, shared: false);
                if (groundId != 0)
                    sends.Add(() => SendGroundItem(player, groundId, worldItem,
                        $"0x02bb Genesis Tree reward drop 0x{groundId:x}", justDropped: true));
            }
        }
        foreach (var send in sends) await TryNotifyAsync(send);
    }

    // ---- Reward generation (evaluating all 88 brequel_*_fruit_* passive stats) ----

    sealed class GoldGrant
    {
        public bool Any;
        public uint Total;
    }

    static List<Item> RollRewardsCore(Player player, int subTree, int itemLevel, IReadOnlyDictionary<uint, int> stats, Random rng, GoldGrant? goldGrant)
    {
        return subTree switch
        {
            SubTreeEquipment => RollEquipmentRewards(player, itemLevel, stats, rng),
            SubTreeCurrency => RollCurrencyRewardsAsync(player, itemLevel, stats, rng, goldGrant),
            SubTreeUniques => RollUniqueRewards(player, itemLevel, stats, rng),
            SubTreeMisc => RollMiscRewards(player, itemLevel, stats, rng),
            _ => [],
        };
    }

    /// <summary>Rolls all reward items for a harvested Wombgift using the player's allocated Genesis Tree stats.</summary>
    public static async Task<List<Item>> RollRewardsAsync(
        Player player, int subTree, int itemLevel, IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        var gold = new GoldGrant();
        var rewards = RollRewardsCore(player, subTree, itemLevel, stats, rng, gold);
        if (gold.Any)
            await TryNotifyAsync(() => PlayerOf(player).Send(InstanceEntities.Gold(gold.Total),
                $"0x02aa gold: {gold.Total} (Genesis Tree Lavish Wombgift Encrusted Fruit)"));
        return rewards;
    }

    static int RollItemCount(int additionalPct, Random rng)
    {
        int count = 1 + Math.Max(0, additionalPct) / 100;
        int rem = Math.Max(0, additionalPct) % 100;
        if (rem > 0 && rng.Next(100) < rem) count++;
        return count;
    }

    // ---- 1. Equipment Wombgift (Provisioning) ----

    static List<Item> RollEquipmentRewards(Player player, int baseIlvl, IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        int count = RollItemCount(StatVal(stats, Stat.BrequelEquipmentFruitAdditionalItemPct), rng);
        // shortcut: 3.29 confirms an inherent chance; use 10% until the rate is measured.
        if (rng.Next(100) < 10) count++;
        int addIlvlPct = StatVal(stats, Stat.BrequelEquipmentFruitAdditionalItemLevelPct);
        int modTierRating = StatVal(stats, Stat.BrequelEquipmentFruitModTierRatingPlus);
        int divineRolls = StatVal(stats, Stat.BrequelEquipmentFruitXDivineRolls);
        int luckySocketRolls = StatVal(stats, Stat.BrequelEquipmentFruitWeaponAndArmourXLuckySocketNumberAndLinksRolls);
        bool randomQuality = StatVal(stats, Stat.BrequelEquipmentFruitWeaponAndArmourRandomQuality) > 0;
        bool removeLowest = StatVal(stats, Stat.BrequelEquipmentFruitRemoveLowestLevelModifier) > 0;
        int fracturedPct = StatVal(stats, Stat.BrequelEquipmentFruitFracturedChancePct);
        bool jewelEnabled = StatVal(stats, Stat.BrequelEquipmentFruitJewelEnabled) > 0;

        var tagWeights = BuildEquipmentTagMultipliers(stats);
        var results = new List<Item>(count);

        for (int i = 0; i < count; i++)
        {
            // shortcut: use a two-level spread around map-tier wombs until the native distribution is measured.
            int ilvl = baseIlvl >= 68 ? baseIlvl + rng.Next(-2, 3) : baseIlvl;
            int remIlvl = addIlvlPct;
            while (remIlvl > 0)
            {
                if (remIlvl >= 100 || rng.Next(100) < remIlvl) ilvl++;
                remIlvl -= 100;
            }
            ilvl = Math.Clamp(ilvl, 1, 86);

            if (PickEquipmentBase(catalog, ilvl, stats, jewelEnabled, rng) is not { } baseType) continue;

            // Lucky socket & link rolls on weapons and armour. The bonus rolls intentionally ignore the item-level socket
            // cap (Genesis Tree "X lucky socket number and links rolls"); the initial roll still uses the capped table.
            var (sockets, links) = RollLuckySockets(catalog, baseType, ilvl, luckySocketRolls, rng,
                ignoreLevelSocketLimit: true);
            byte quality = randomQuality && baseType.Components.Contains("Quality")
                ? (byte)rng.Next(1, 31)
                : (byte)0;

            var item = ItemCatalog.Create(baseType, sockets, links, random: rng) with
            {
                ItemLevel = (byte)ilvl,
                Quality = quality,
                Identified = true,
            };

            item = RollWeightedRareEquipment(item, baseType, catalog, rolls, modTierRating, tagWeights, rng);

            // Severing: remove lowest required-level explicit modifier.
            if (removeLowest)
                item = RemoveLowestLevelExplicit(item, catalog.Mods);

            // Divine rolls: keep best average roll percentile across 1 + divineRolls attempts.
            if (divineRolls > 0)
                item = ApplyLuckyDivineRolls(item, catalog.Mods, rolls, divineRolls, rng);

            // Solid Cysts: chance to fracture one explicit mod.
            if (fracturedPct > 0 && rng.Next(100) < fracturedPct && ItemRolls.FractureDropped(item, baseType, rng) is { } fractured)
                item = fractured;

            results.Add(item);
        }

        return results;
    }

    static Dictionary<string, double> BuildEquipmentTagMultipliers(IReadOnlyDictionary<uint, int> stats)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        void Add(uint statKey, params string[] tags)
        {
            int pct = StatVal(stats, statKey);
            if (pct == 0) return;
            double mult = Math.Max(0.05, (100 + pct) / 100.0);
            foreach (string t in tags)
                map[t] = map.TryGetValue(t, out double cur) ? cur * mult : mult;
        }
        Add(Stat.BrequelEquipmentFruitPhysicalModifierChancePlusPct, "physical", "physical_damage");
        Add(Stat.BrequelEquipmentFruitFireModifierChancePlusPct, "fire");
        Add(Stat.BrequelEquipmentFruitColdModifierChancePlusPct, "cold", "cold_damage", "elemental");
        Add(Stat.BrequelEquipmentFruitLightningModifierChancePlusPct, "lightning", "lightning_damage", "elemental");
        Add(Stat.BrequelEquipmentFruitChaosModifierChancePlusPct, "chaos", "chaos_damage");
        Add(Stat.BrequelEquipmentFruitLifeModifierChancePlusPct, "life");
        Add(Stat.BrequelEquipmentFruitManaModifierChancePlusPct, "mana");
        Add(Stat.BrequelEquipmentFruitDefenceModifierChancePlusPct, "defences");
        Add(Stat.BrequelEquipmentFruitAttributeModifierChancePlusPct, "attribute");
        Add(Stat.BrequelEquipmentFruitResistanceModifierChancePlusPct, "resistance", "elemental_resistance", "chaos_resistance");
        Add(Stat.BrequelEquipmentFruitAttackModifierChancePlusPct, "attack");
        Add(Stat.BrequelEquipmentFruitCasterModifierChancePlusPct, "caster");
        Add(Stat.BrequelEquipmentFruitCriticalModifierChancePlusPct, "critical");
        Add(Stat.BrequelEquipmentFruitSpeedModifierChancePlusPct, "speed");
        return map;
    }

    static ItemCatalog.BaseType? PickEquipmentBase(
        ItemCatalog catalog, int ilvl, IReadOnlyDictionary<uint, int> stats, bool jewelEnabled, Random rng)
    {
        double armourPct = StatVal(stats, Stat.BrequelEquipmentFruitArmourChancePlusPct);
        double jewelleryPct = StatVal(stats, Stat.BrequelEquipmentFruitJewelleryChancePlusPct);
        double dexFinal = StatVal(stats, Stat.BrequelEquipmentFruitDexterityRequirementChancePlusPctFinal);
        double strFinal = StatVal(stats, Stat.BrequelEquipmentFruitStrengthRequirementChancePlusPctFinal);
        double intFinal = StatVal(stats, Stat.BrequelEquipmentFruitIntelligenceRequirementChancePlusPctFinal);

        var candidates = new List<(ItemCatalog.BaseType Base, double Weight)>();
        double total = 0;

        foreach (var t in catalog.All)
        {
            if (!ItemDrops.Droppable(t) || t.DropLevel > ilvl
                || !ItemDrops.EquipmentClasses.Contains(t.Class) || !(IsArmourClass(t.Class) || IsJewelleryClass(t.Class))) continue;
            if (t.Class == "Jewel" && !jewelEnabled) continue;

            double w = 1.0;
            // Bias toward bases near the wombgift's item level.
            if (t.DropLevel >= Math.Max(1, ilvl - 15)) w *= 3.0;

            // Broad category multiplier.
            if (IsArmourClass(t.Class)) w *= Math.Max(0.05, (100 + armourPct) / 100.0);
            else if (IsJewelleryClass(t.Class)) w *= Math.Max(0.05, (100 + jewelleryPct) / 100.0);

            // Specific slot multiplier.
            double slotPct = t.Class switch
            {
                "Shield" => StatVal(stats, Stat.BrequelEquipmentFruitShieldChancePlusPct),
                "Helmet" => StatVal(stats, Stat.BrequelEquipmentFruitHelmetChancePlusPct),
                "Body Armour" => StatVal(stats, Stat.BrequelEquipmentFruitBodyArmourChancePlusPct),
                "Boots" => StatVal(stats, Stat.BrequelEquipmentFruitBootsChancePlusPct),
                "Gloves" => StatVal(stats, Stat.BrequelEquipmentFruitGlovesChancePlusPct),
                "Belt" => StatVal(stats, Stat.BrequelEquipmentFruitBeltChancePlusPct),
                "Ring" => StatVal(stats, Stat.BrequelEquipmentFruitRingChancePlusPct),
                "Amulet" => StatVal(stats, Stat.BrequelEquipmentFruitAmuletChancePlusPct),
                "Jewel" => StatVal(stats, Stat.BrequelEquipmentFruitJewelChancePlusPct),
                _ => 0,
            };
            w *= Math.Max(0.05, (100 + slotPct) / 100.0);

            // Attribute requirement final multipliers.
            var req = catalog.Requirements(t);
            if (req.Dex > 0 && dexFinal != 0) w *= Math.Max(0.05, (100 + dexFinal) / 100.0);
            if (req.Str > 0 && strFinal != 0) w *= Math.Max(0.05, (100 + strFinal) / 100.0);
            if (req.Int > 0 && intFinal != 0) w *= Math.Max(0.05, (100 + intFinal) / 100.0);

            if (w <= 0) continue;
            candidates.Add((t, w));
            total += w;
        }

        if (candidates.Count == 0 || total <= 0) return null;
        double pick = rng.NextDouble() * total;
        foreach (var (b, w) in candidates)
        {
            if (pick < w) return b;
            pick -= w;
        }
        return candidates[^1].Base;
    }

    static Item RollWeightedRareEquipment(
        Item item, ItemCatalog.BaseType baseType, ItemCatalog catalog, ItemRolls rolls,
        int modTierRating, Dictionary<string, double> tagWeights, Random rng)
    {
        if (!baseType.Components.Contains("Mods")) return item;
        var pool = rolls.Pool(baseType, item);
        if (pool.Count == 0) return rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = true };

        bool isJewel = baseType.Class is "Jewel" or "AbyssJewel";
        var (maxPrefix, maxSuffix) = rolls.RareMaxAffixes(item);
        int targetCount = isJewel
            ? (rng.Next(20) < 13 ? 3 : 4)
            : rng.Next(12) switch { < 7 => 4, < 10 => 5, _ => 6 };
        targetCount = Math.Min(targetCount, maxPrefix + maxSuffix);

        double TagWeight(ModCatalog.Mod mod, int weight)
        {
            double result = weight;
            foreach (string tag in mod.Tags)
                result *= tagWeights.GetValueOrDefault(tag, 1);
            return result;
        }

        var weighted = pool.Where(p => p.Weight > 0)
            .Select(p => (p.Mod, Weight: TagWeight(p.Mod, p.Weight))).Where(p => p.Weight > 0).ToList();
        if (modTierRating > 0)
        {
            weighted = weighted.GroupBy(p => (p.Mod.GenerationType, p.Mod.ModType, p.Mod.Families.FirstOrDefault()))
                .SelectMany(family =>
                {
                    var levels = family.Select(p => p.Mod.Level).Distinct().Order().ToArray();
                    // shortcut: use one tier per 20 rating until the native cutoffs are measured.
                    int minLevel = levels[Math.Min(modTierRating / 20, levels.Length - 1)];
                    var kept = family.Where(p => p.Mod.Level >= minLevel).ToArray();
                    double scale = family.Sum(p => p.Weight) / kept.Sum(p => p.Weight);
                    return kept.Select(p => (p.Mod, Weight: p.Weight * scale));
                }).ToList();
        }

        var chosen = new List<ModCatalog.Mod>(targetCount);
        bool Fits(ModCatalog.Mod mod) =>
            chosen.Count(c => c.GenerationType == mod.GenerationType) < (mod.GenerationType == ItemRolls.Prefix ? maxPrefix : maxSuffix)
            && mod.CanGenerateWith(baseType.Tags, chosen)
            && !chosen.Any(c => c.Hash == mod.Hash || c.Families.Intersect(mod.Families).Any());

        while (chosen.Count < targetCount)
        {
            var allowed = weighted.Where(p => Fits(p.Mod)).ToList();
            double totalWeight = allowed.Sum(p => p.Weight);
            if (allowed.Count == 0 || totalWeight <= 0) break;

            double pick = rng.NextDouble() * totalWeight;
            ModCatalog.Mod selected = allowed[^1].Mod;
            foreach (var (m, w) in allowed)
            {
                if (pick < w) { selected = m; break; }
                pick -= w;
            }
            chosen.Add(selected);
        }

        // Fallback to standard Roll for rare name + final assembly if needed.
        var named = rolls.Roll(item, ItemRarity.Rare, rng);
        var keptImplicits = item.Mods.Where(m => m.Section != ModSection.Explicit);
        var explicits = chosen.OrderBy(m => m.GenerationType).Select(m => m.Roll(ModSection.Explicit, rng));
        return named with
        {
            Rarity = ItemRarity.Rare,
            Identified = true,
            Mods = [.. keptImplicits, .. explicits],
        };
    }

    static Item RemoveLowestLevelExplicit(Item item, ModCatalog mods)
    {
        int worstIndex = -1;
        int worstLevel = int.MaxValue;
        int explicitCount = 0;
        for (int i = 0; i < item.Mods.Count; i++)
        {
            if (item.Mods[i].Section != ModSection.Explicit) continue;
            explicitCount++;
            int lvl = mods.ByHash(item.Mods[i].Hash)?.Level ?? 0;
            if (lvl < worstLevel) { worstLevel = lvl; worstIndex = i; }
        }
        if (explicitCount <= 1 || worstIndex < 0) return item;
        var next = item.Mods.Where((_, idx) => idx != worstIndex).ToArray();
        return item with { Mods = next };
    }

    static Item ApplyLuckyDivineRolls(Item item, ModCatalog mods, ItemRolls rolls, int extraRolls, Random rng)
    {
        Item best = item;
        double bestScore = ScoreRollPercentile(item, mods);
        int tries = Math.Clamp(extraRolls, 1, 10);
        for (int i = 0; i < tries; i++)
        {
            if (rolls.Reforge(item, rng) is not { } candidate) break;
            double score = ScoreRollPercentile(candidate, mods);
            if (score > bestScore) { bestScore = score; best = candidate; }
        }
        return best;
    }

    static double ScoreRollPercentile(Item item, ModCatalog mods)
    {
        double sum = 0;
        int count = 0;
        foreach (var im in item.Mods)
        {
            if (im.Section != ModSection.Explicit || mods.ByHash(im.Hash) is not { } mod) continue;
            for (int i = 0; i < im.Values.Count && i < mod.Stats.Count; i++)
            {
                var (min, max) = mod.RangeAt(i);
                sum += max > min ? (double)(im.Values[i] - min) / (max - min) : 1.0;
                count++;
            }
        }
        return count > 0 ? sum / count : 0;
    }

    // ---- 2. Currency Wombgift (Lavish) ----

    static List<Item> RollCurrencyRewardsAsync(
        Player player, int ilvl, IReadOnlyDictionary<uint, int> stats, Random rng, GoldGrant? goldGrant = null)
    {
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);

        int count = RollItemCount(StatVal(stats, Stat.BrequelCurrencyFruitAdditionalItemPct), rng);
        if (StatVal(stats, Stat.BrequelCurrencyFruitAdditional3ItemsPct) is int p3 and > 0 && rng.Next(100) < p3)
            count += 3;
        if (StatVal(stats, Stat.BrequelCurrencyFruitAdditional10ItemsPct) is int p10 and > 0 && rng.Next(100) < p10)
            count += 10;

        int luckyRolls = Math.Clamp(StatVal(stats, Stat.BrequelCurrencyFruitXLuckyRolls), 0, 5);
        var foulborn = ilvl >= 68 && StatVal(stats, Stat.BrequelCurrencyFruitCanCreateMutatedCurrency) > 0
            ? FoulbornCurrencyIds.Select(catalog.ById).OfType<ItemCatalog.BaseType>()
                .Where(type => type.Supported && type.DropLevel <= ilvl).ToArray()
            : [];
        int mutatedPct = StatVal(stats, Stat.BrequelCurrencyFruitMutatedCurrencyChancePlusPct);
        bool canGraft = StatVal(stats, Stat.BrequelCurrencyFruitCanCreateGraftCurrency) > 0;
        int graftPct = StatVal(stats, Stat.BrequelCurrencyFruitGraftCurrencyChancePlusPct);
        int fullStackPct = StatVal(stats, Stat.BrequelCurrencyFruitFullStackChancePct);
        int goldPct = StatVal(stats, Stat.BrequelCurrencyFruitGoldChancePct);
        bool toShards = StatVal(stats, Stat.BrequelCurrencyFruitBasicCurrencyConvertedToShards) > 0;

        // Identify common currency eligible for the separate shard conversion.
        var weightById = ItemDrops.Currency.ToDictionary(c => c.Id, c => c.Weight, StringComparer.OrdinalIgnoreCase);
        var rawDrops = new List<ItemDrops.Drop>(count);

        for (int i = 0; i < count; i++)
        {
            if (goldPct > 0 && rng.Next(100) < goldPct)
            {
                long gold = rng.Next(250, 750) * Math.Max(1, ilvl / 10);
                if (!HardcoreProgressBlocked(player))
                {
                    var stash = PersonalStashOf(player);
                    uint total = stash.AddGold(gold);
                    if (goldGrant is not null)
                    {
                        goldGrant.Any = true;
                        goldGrant.Total = total;
                    }
                }
                continue;
            }

            // Chance to roll Foulborn currency (Flawed Seeds / Mutation Cultivation).
            if (foulborn.Length > 0 && rng.NextDouble() < Math.Clamp(0.08 * (100 + mutatedPct) / 100.0, 0.01, 0.65))
            {
                var ft = foulborn[rng.Next(foulborn.Length)];
                ushort stack = fullStackPct > 0 && rng.Next(100) < fullStackPct ? ft.MaxStack : (ushort)1;
                rawDrops.Add(new(ItemCatalog.Create(ft) with { StackSize = stack, ItemLevel = (byte)Math.Clamp(ilvl, 1, 100) }, ft));
                continue;
            }

            // Chance to roll Breach / Graft currency (Grasping Flesh).
            if (canGraft && rng.NextDouble() < Math.Clamp(0.10 * (100 + graftPct) / 100.0, 0.01, 0.65))
            {
                var eligible = GraftCurrencyIds.Select(catalog.ById).OfType<ItemCatalog.BaseType>().Where(t => t.Supported).ToArray();
                if (eligible.Length > 0)
                {
                    var gt = eligible[rng.Next(eligible.Length)];
                    ushort stack = fullStackPct > 0 && rng.Next(100) < fullStackPct ? gt.MaxStack : (ushort)1;
                    rawDrops.Add(new(ItemCatalog.Create(gt) with { StackSize = stack, ItemLevel = (byte)Math.Clamp(ilvl, 1, 100) }, gt));
                    continue;
                }
            }

            // Standard currency drop with Fertile Genesis lucky rolls (keep rarest = lowest weight).
            ItemDrops.Drop? best = null;
            double bestWeight = double.MaxValue;
            for (int r = 0; r <= luckyRolls; r++)
            {
                if (drops.CurrencyDropWithWeight(ilvl, rng) is not { } candidate) continue;
                if (best is null || candidate.Weight < bestWeight)
                {
                    best = candidate.Drop;
                    bestWeight = candidate.Weight;
                }
            }
            if (best is null) continue;

            // Reflexive Contractions: convert common basic currency (weight >= 90) into higher-tier shards.
            if (toShards && weightById.GetValueOrDefault(best.Type.Id, 0) >= 90)
            {
                var shards = ShardCurrencyIds.Select(catalog.ById).OfType<ItemCatalog.BaseType>().Where(t => t.Supported).ToArray();
                if (shards.Length > 0)
                {
                    var st = shards[rng.Next(shards.Length)];
                    ushort stack = (ushort)Math.Clamp(rng.Next(1, 5), 1, st.MaxStack);
                    best = new(ItemCatalog.Create(st) with { StackSize = stack, ItemLevel = (byte)Math.Clamp(ilvl, 1, 100) }, st);
                }
            }

            // Wild Growth: chance for a full stack.
            if (fullStackPct > 0 && best.Type.MaxStack > 1 && rng.Next(100) < fullStackPct)
                best = best with { Item = best.Item with { StackSize = best.Type.MaxStack } };

            rawDrops.Add(best);
        }

        return [.. ItemDrops.Stacked(rawDrops).Select(d => d.Item)];
    }

    // ---- 3. Unique Wombgift (Ancient) & Foulborn Unique Mutation ----

    static List<Item> RollUniqueRewards(Player player, int ilvl, IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        var catalog = ItemsFor(player);
        var uniques = UniquesFor(player);
        var drops = DropsFor(player);
        var rolls = RollsFor(player);

        int count = RollItemCount(StatVal(stats, Stat.BrequelUniqueFruitAdditionalItemPct), rng);
        int luckyRolls = Math.Clamp(StatVal(stats, Stat.BrequelUniqueFruitXLuckyRolls), 0, 5);
        int mutationPct = StatVal(stats, Stat.BrequelUniqueFruitMutationChancePlusPct);
        int multiMutationPct = StatVal(stats, Stat.BrequelUniqueFruitMultipleMutationChancePct);
        int specialPct = StatVal(stats, Stat.BrequelUniqueFruitSpecialUniqueChancePlusPct);
        bool corruptNonMutated = StatVal(stats, Stat.BrequelUniqueFruitNonMutatedItemsAreCorrupted) > 0;
        bool randomQuality = StatVal(stats, Stat.BrequelUniqueFruitWeaponAndArmourRandomQuality) > 0;
        int luckySocketRolls = StatVal(stats, Stat.BrequelUniqueFruitWeaponAndArmourXLuckySocketNumberAndLinksRolls);

        var specialSet = new HashSet<string>(BreachSpecialUniqueNames, StringComparer.OrdinalIgnoreCase);
        var weightedPool = BuildWeightedUniquePool(catalog, uniques, drops, ilvl, stats, specialSet, specialPct);
        if (weightedPool.Count == 0) return [];

        var results = new List<Item>(count);

        for (int i = 0; i < count; i++)
        {
            // Recessive Genes: lucky rolls pick the rarest unique (lowest stock weight).
            UniqueCatalog.Definition? chosenDef = null;
            double rarestStockWeight = double.MaxValue;
            for (int r = 0; r <= luckyRolls; r++)
            {
                var def = PickWeightedUnique(weightedPool, rng);
                if (def is null) continue;
                double sw = drops.UniqueWeight(def.Name);
                if (chosenDef is null || sw < rarestStockWeight) { chosenDef = def; rarestStockWeight = sw; }
            }
            if (chosenDef is null) continue;
            if (uniques.Create(chosenDef, rng) is not { } item) continue;

            var baseType = catalog.ByHash(item.TypeHash);
            item = item with { ItemLevel = (byte)Math.Clamp(ilvl, 1, 86), Identified = true };

            // Lucky sockets/links & random quality.
            if (baseType is not null && (IsWeaponClass(baseType.Class) || IsArmourClass(baseType.Class)))
            {
                if (luckySocketRolls > 0)
                {
                    // Unique Wombgift lucky wall socket/link rolls stay within the item-level cap (the equipment Wombgift
                    // path above alone opts into the bonus uncapped rolls).
                    var (sockets, links) = RollLuckySockets(catalog, baseType, ilvl, luckySocketRolls, rng);
                    if (sockets.Count > 0) item = item with { Sockets = sockets, Links = links };
                }
                if (randomQuality && baseType.Components.Contains("Quality"))
                    item = item with { Quality = (byte)rng.Next(1, 31) };
            }

            // Foulborn Unique mutation (base 20% chance scaled by mutation_chance_+%; -100% disables mutations).
            double mutateChance = Math.Clamp(FoulbornBaseChance * (100 + mutationPct) / 100.0, 0.0, 0.95);
            bool mutated = false;
            if (mutateChance > 0 && rng.NextDouble() < mutateChance)
            {
                int mutationCount = (multiMutationPct > 0 && rng.Next(100) < multiMutationPct) ? 2 : 1;
                if (TryMutateUniqueFoulborn(item, chosenDef, catalog, mutationCount, rng) is { } foulborn)
                {
                    item = foulborn;
                    mutated = true;
                }
            }

            // Corrupted Flesh: non-mutated uniques are corrupted (with a chance for corrupted implicit).
            if (!mutated && corruptNonMutated && !item.Corrupted)
            {
                item = item with { Corrupted = true };
                if (baseType is not null)
                {
                    var corrPool = rolls.CorruptedImplicitPool(baseType, ilvl);
                    if (corrPool.Count > 0 && rng.Next(4) == 0)
                    {
                        int tw = corrPool.Sum(p => p.Weight);
                        int pick = rng.Next(Math.Max(1, tw));
                        ModCatalog.Mod pickedMod = corrPool[^1].Mod;
                        foreach (var (m, w) in corrPool) { if (pick < w) { pickedMod = m; break; } pick -= w; }
                        var nonImpl = item.Mods.Where(m => m.Section != ModSection.Implicit);
                        item = item with { Mods = [pickedMod.Roll(ModSection.Implicit, rng), .. nonImpl] };
                    }
                }
            }

            results.Add(item);
        }

        return results;
    }

    static List<(UniqueCatalog.Definition Def, double Weight)> BuildWeightedUniquePool(
        ItemCatalog catalog, UniqueCatalog uniques, ItemDrops drops, int ilvl,
        IReadOnlyDictionary<uint, int> stats, HashSet<string> specialNames, int specialPct)
    {
        double armourPct = StatVal(stats, Stat.BrequelUniqueFruitArmourChancePlusPct);
        double weaponPct = StatVal(stats, Stat.BrequelUniqueFruitWeaponChancePlusPct);
        double jewelleryPct = StatVal(stats, Stat.BrequelUniqueFruitJewelleryChancePlusPct);
        double dexPct = StatVal(stats, Stat.BrequelUniqueFruitDexterityRequirementChancePlusPct);
        double strPct = StatVal(stats, Stat.BrequelUniqueFruitStrengthRequirementChancePlusPct);
        double intPct = StatVal(stats, Stat.BrequelUniqueFruitIntelligenceRequirementChancePlusPct);

        var list = new List<(UniqueCatalog.Definition, double)>();
        foreach (var def in uniques.All)
        {
            bool isSpecial = specialNames.Contains(def.Name);
            if (!isSpecial && !drops.IsDropEligibleUnique(def, ilvl)) continue;
            if (catalog.ById(def.BaseTypeId) is not { Supported: true } baseType) continue;
            if (baseType.Class is "Map" or "MapKey") continue;

            double w = Math.Max(0.01, drops.UniqueWeight(def.Name));
            if (isSpecial) w *= Math.Max(0.05, (100 + specialPct) / 100.0);

            if (IsArmourClass(baseType.Class)) w *= Math.Max(0.05, (100 + armourPct) / 100.0);
            else if (IsWeaponClass(baseType.Class)) w *= Math.Max(0.05, (100 + weaponPct) / 100.0);
            else if (IsJewelleryClass(baseType.Class)) w *= Math.Max(0.05, (100 + jewelleryPct) / 100.0);

            double slotPct = baseType.Class switch
            {
                "One Hand Sword" or "Thrusting One Hand Sword" or "One Hand Axe" or "One Hand Mace" or "Sceptre" or "Dagger" or "Rune Dagger" or "Claw" =>
                    StatVal(stats, Stat.BrequelUniqueFruit1hWeaponChancePlusPct),
                "Two Hand Sword" or "Two Hand Axe" or "Two Hand Mace" or "Staff" or "Warstaff" =>
                    StatVal(stats, Stat.BrequelUniqueFruit2hWeaponChancePlusPct),
                "Bow" or "Wand" => StatVal(stats, Stat.BrequelUniqueFruitRangedWeaponChancePlusPct),
                "Shield" => StatVal(stats, Stat.BrequelUniqueFruitShieldChancePlusPct),
                "Quiver" => StatVal(stats, Stat.BrequelUniqueFruitQuiverChancePlusPct),
                "Helmet" => StatVal(stats, Stat.BrequelUniqueFruitHelmetChancePlusPct),
                "Body Armour" => StatVal(stats, Stat.BrequelUniqueFruitBodyArmourChancePlusPct),
                "Boots" => StatVal(stats, Stat.BrequelUniqueFruitBootsChancePlusPct),
                "Gloves" => StatVal(stats, Stat.BrequelUniqueFruitGlovesChancePlusPct),
                "Belt" => StatVal(stats, Stat.BrequelUniqueFruitBeltChancePlusPct),
                "Ring" => StatVal(stats, Stat.BrequelUniqueFruitRingChancePlusPct),
                "Amulet" => StatVal(stats, Stat.BrequelUniqueFruitAmuletChancePlusPct),
                "Jewel" or "AbyssJewel" => StatVal(stats, Stat.BrequelUniqueFruitJewelChancePlusPct),
                "LifeFlask" or "ManaFlask" or "HybridFlask" or "UtilityFlask" or "UtilityFlaskCritical" =>
                    StatVal(stats, Stat.BrequelUniqueFruitFlaskChancePlusPct),
                _ => 0,
            };
            w *= Math.Max(0.05, (100 + slotPct) / 100.0);

            var req = catalog.Requirements(baseType);
            if (req.Dex > 0 && dexPct != 0) w *= Math.Max(0.05, (100 + dexPct) / 100.0);
            if (req.Str > 0 && strPct != 0) w *= Math.Max(0.05, (100 + strPct) / 100.0);
            if (req.Int > 0 && intPct != 0) w *= Math.Max(0.05, (100 + intPct) / 100.0);

            if (w > 0) list.Add((def, w));
        }
        return list;
    }

    static UniqueCatalog.Definition? PickWeightedUnique(List<(UniqueCatalog.Definition Def, double Weight)> pool, Random rng)
    {
        double total = 0;
        for (int i = 0; i < pool.Count; i++) total += pool[i].Weight;
        if (total <= 0) return null;
        double pick = rng.NextDouble() * total;
        for (int i = 0; i < pool.Count; i++)
        {
            if (pick < pool[i].Weight) return pool[i].Def;
            pick -= pool[i].Weight;
        }
        return pool[^1].Def;
    }

    /// <summary>Mutates 1 or 2 explicit modifiers on <paramref name="item"/> into their own Foulborn counterparts. A unique
    /// with no <c>unique_item_foulborn_mods</c> original on the item is not mutated: retail has no Foulborn version of it.</summary>
    static Item? TryMutateUniqueFoulborn(Item item, UniqueCatalog.Definition def, ItemCatalog catalog, int count, Random rng) =>
        Foulborn(item, def.Name, catalog.Mods, count, rng);

    // ---- 4. Misc Wombgift (Mysterious) ----

    static List<Item> RollMiscRewards(Player player, int ilvl, IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);

        int count = RollItemCount(StatVal(stats, Stat.BrequelMiscFruitAdditionalItemPct), rng);
        double commonMult = Math.Max(0.1, (100 + StatVal(stats, Stat.BrequelMiscFruitCommonRewardsChancePlusPct)) / 100.0);
        double rarerMult = Math.Max(0.1, (100 + StatVal(stats, Stat.BrequelMiscFruitRarerRewardsChancePlusPct)) / 100.0);
        bool otherFruits = StatVal(stats, Stat.BrequelMiscFruitOtherFruitsEnabled) > 0;
        double eqFruitMult = Math.Max(0.1, (100 + StatVal(stats, Stat.BrequelMiscFruitEquipmentFruitChancePlusPct)) / 100.0);
        double curFruitMult = Math.Max(0.1, (100 + StatVal(stats, Stat.BrequelMiscFruitCurrencyFruitChancePlusPct)) / 100.0);
        double uniqFruitMult = Math.Max(0.1, (100 + StatVal(stats, Stat.BrequelMiscFruitUniqueFruitChancePlusPct)) / 100.0);

        var results = new List<Item>(count);

        for (int i = 0; i < count; i++)
        {
            double wScarab = 35 * commonMult;
            double wCard = 30 * commonMult;
            double wGem = 20 * commonMult;
            double wRareReward = 15 * rarerMult;
            double wFruit = otherFruits ? 12 * ((eqFruitMult + curFruitMult + uniqFruitMult) / 3.0) : 0;
            // ESTIMATED: high-level gifts have a small special-map chance; use 83 and a rare weight of 2 until measured.
            double wSpecialMap = ilvl >= 83 ? 2 * rarerMult : 0;
            double total = wScarab + wCard + wGem + wRareReward + wFruit + wSpecialMap;
            double roll = rng.NextDouble() * total;

            if (roll < wSpecialMap)
            {
                if (AtlasKeystoneMechanics.RollSpecialMap(player, ilvl, rng) is { } special)
                {
                    results.Add(special);
                    continue;
                }
                // A failed special-map roll falls through to the remaining pools: redraw over their full weight instead
                // of subtracting wSpecialMap from the same roll, which would bias toward the lower-index pools.
                double rest = total - wSpecialMap;
                if (rest <= 0) continue;
                roll = rng.NextDouble() * rest;
            }
            else
            {
                roll -= wSpecialMap;
            }

            if (roll < wFruit && otherFruits)
            {
                double ftot = eqFruitMult + curFruitMult + uniqFruitMult;
                double fp = rng.NextDouble() * ftot;
                string fid = fp < eqFruitMult ? EquipmentFruitId
                    : fp < eqFruitMult + curFruitMult ? CurrencyFruitId
                    : UniqueItemFruitId;
                if (CreateWombgift(player, fid, ilvl, rng) is { } fruit) { results.Add(fruit); continue; }
            }
            roll -= wFruit;

            if (roll < wScarab && drops.Scarab(rng, ilvl, null, null) is { } scarab)
            {
                results.Add(scarab.Item);
                continue;
            }
            roll -= wScarab;

            if (roll < wCard)
            {
                // ESTIMATED: estimated share of decks within card rewards until retail weights are measured.
                if (rng.Next(4) == 0 && catalog.ById("Metadata/Items/DivinationCards/DivinationCardDeck") is { Supported: true } deck)
                {
                    results.Add(ItemCatalog.Create(deck));
                    continue;
                }
                if (drops.Card(rng, ilvl, null) is { } card)
                {
                    results.Add(card.Item with { StackSize = (ushort)Math.Min(rng.Next(1, 3), (int)card.Type.MaxStack) });
                    continue;
                }
            }
            roll -= wCard;

            if (roll < wGem && drops.GemDrop(ilvl, rng) is { } gem)
            {
                var item = gem.Item with { Quality = (byte)rng.Next(10, 21) };
                if (catalog.Gem(gem.Type) is { Thresholds.Count: > 1 } definition)
                {
                    int maxLevel = definition.MaxLevel;
                    int effect = definition.Variant(item.GemVariant).Effect;
                    while (effect >= 0 && maxLevel > 1 && SkillsFor(player).PlayerLevelReq(effect, maxLevel) > ilvl)
                        maxLevel--;

                    // ESTIMATED: the retail gem-level distribution is unpublished; use the upper levels until sampled.
                    int gemLevel = rng.Next(Math.Min(15, maxLevel), maxLevel + 1);
                    item = item with { GemExperience = definition.ExperienceFor(gemLevel) };
                }
                results.Add(item);
                continue;
            }

            // Rarer rewards: Hivebrain Gland, Flesh of Xesht, or high-tier currency fallback.
            string[] rareIds =
            [
                "Metadata/Items/MapFragments/CurrencyBrequelBossKey",
                "Metadata/Items/Currency/CurrencyBreachUpgradeUniqueGeneral",
            ];
            var rareBases = rareIds.Select(catalog.ById).OfType<ItemCatalog.BaseType>().Where(t => t.Supported).ToArray();
            if (rareBases.Length > 0)
            {
                var picked = rareBases[rng.Next(rareBases.Length)];
                results.Add(ItemCatalog.Create(picked) with { ItemLevel = (byte)Math.Clamp(ilvl, 1, 100) });
            }
            else if (drops.CurrencyDrop(ilvl, rng) is { } fallback)
            {
                results.Add(fallback.Item);
            }
        }

        return results;
    }

    // ---- Shared item rolling utilities ----

    static (IReadOnlyList<ItemSocket> Sockets, IReadOnlyList<byte>? Links) RollLuckySockets(
        ItemCatalog catalog, ItemCatalog.BaseType baseType, int ilvl, int extraRolls, Random rng, bool ignoreLevelSocketLimit = false)
    {
        var best = catalog.DropSockets(baseType, ilvl, rng);
        if (extraRolls <= 0 || best.Sockets.Count == 0) return best;

        static int SocketScore(IReadOnlyList<ItemSocket> s, IReadOnlyList<byte>? l) =>
            s.Count * 10 + (l is { Count: > 0 } ? l.Max() * 15 : 0);

        int bestScore = SocketScore(best.Sockets, best.Links);
        int tries = Math.Clamp(extraRolls, 1, 80);
        for (int i = 0; i < tries; i++)
        {
            var next = catalog.DropSockets(baseType, ilvl, rng, quality: 0, noWhite: false, ignoreLevelSocketLimit: ignoreLevelSocketLimit);
            int score = SocketScore(next.Sockets, next.Links);
            if (score > bestScore) { bestScore = score; best = next; }
        }
        return best;
    }

    static int StatVal(IReadOnlyDictionary<uint, int> stats, uint key) => stats.GetValueOrDefault(key);

    static bool IsArmourClass(string c) => c is "Body Armour" or "Helmet" or "Gloves" or "Boots" or "Shield";
    static bool IsWeaponClass(string c) => c is "One Hand Sword" or "Thrusting One Hand Sword" or "One Hand Axe" or "One Hand Mace"
        or "Sceptre" or "Dagger" or "Rune Dagger" or "Claw" or "Wand" or "Two Hand Sword" or "Two Hand Axe" or "Two Hand Mace"
        or "Staff" or "Warstaff" or "Bow" or "Quiver";
    static bool IsJewelleryClass(string c) => c is "Ring" or "Amulet" or "Belt" or "Jewel" or "AbyssJewel";
}

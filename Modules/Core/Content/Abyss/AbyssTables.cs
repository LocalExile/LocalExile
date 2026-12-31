using GameServer.Core;

namespace GameServer.Modules.Abyss;

/// <summary>
/// The Abyss encounter's numbers, each with where it comes from: [data] is a client table, [capture] is measured on the two
/// official Abyss captures (a level 61 and a level 45 area, 72 crack creates between them), [ESTIMATE] is a value neither
/// of them shows. What the client tables name is read in <see cref="LoadGameData"/>. Table rows are looked up by Id in the
/// client tables; no row number of a capture is sent.
/// </summary>
public static class AbyssTables
{
    /// <summary>The cracks, the pit and the plinth [data: object types].</summary>
    public const string CrackType = "Metadata/MiscellaneousObjects/Abyss/AbyssCrack";
    public const string PitType = "Metadata/MiscellaneousObjects/Abyss/AbyssFinalNodeBase";
    public const string PlinthType = "Metadata/MiscellaneousObjects/Abyss/AbyssPlinth";

    /// <summary>The plinth's art, a closed platform carrying the chest [capture 1/1].</summary>
    public const string PlinthAo = "Metadata/Effects/Environment/League_AbyssTwo/AbyssCirclePlatform/AbyssCirclePlatformClosedChest_01.ao";

    /// <summary>The reward chest the level 45 capture created at the pit's cell (a Chests row, "Greater Abyssal Trove"
    /// [capture 1/1, data]). The Chests table has 14 more <c>LeagueAbyss/FinalChest*</c> rows (Magic, Armour, Currency,
    /// Weapon...) whose ordinary weights are not captured [ESTIMATE: this is the default]. Its
    /// own .ot is not among the extracted object types: the row's InheritsFrom (<see cref="ChestParentType"/>) gives the
    /// components, the same list the captured create has.</summary>
    public const string RewardChest = "Metadata/Chests/LeagueAbyss/FinalChestRareJewellery";
    public const string ChestParentType = "Metadata/Chests/Abyss/AbyssFinalChestTrove";
    public const string PitChestParentType = "Metadata/Chests/Abyss/AbyssPitChestBase";
    public const string ScarabChest = "Metadata/Chests/LeagueAbyss/FinalChestRareScarabs";
    public const string LesserScarabChest = "Metadata/Chests/LeagueAbyss/FinalChestMagicScarabs";
    public const string ScarabChestParentType = "Metadata/Chests/Abyss/AbyssFinalChestBase";

    /// <summary>Skittering Darkness enables the replacement, but its weight is absent from the client tables [ESTIMATE].</summary>
    public const int ScarabChestChancePct = 25;
    public static bool HasScarabChest { get; private set; }
    public static int ScarabChestQuantityPct { get; private set; }
    public static bool HasLesserScarabChest { get; private set; }
    public static int LesserScarabChestQuantityPct { get; private set; }
    internal sealed record FinalReward(string Path, string Parent, int Weight, int Quantity, int Rarity, bool HardMode);
    static FinalReward[] finalRewards = [];
    const string CurrencyChestPath = "Metadata/Chests/LeagueAbyss/FinalChestRareCurrency";
    const string CurrencyChestHardModePath = "Metadata/Chests/LeagueAbyss/FinalChestRareCurrencyHardMode";
    const string MagicCurrencyChestPath = "Metadata/Chests/LeagueAbyss/FinalChestMagicCurrency";
    const string MagicCurrencyChestHardModePath = "Metadata/Chests/LeagueAbyss/FinalChestMagicCurrencyHardMode";
    const string PitMagicChestPath = "Metadata/Chests/LeagueAbyss/ChestMagic";
    const string PitMagicCurrencyChestPath = "Metadata/Chests/LeagueAbyss/ChestMagicCurrency";
    const string PitMagicCurrencyChestHardModePath = "Metadata/Chests/LeagueAbyss/ChestMagicCurrencyHardMode";

    internal static FinalReward? FinalRow(string? path) => finalRewards.FirstOrDefault(r => r.Path == path);

    /// <summary>Whether a chest path is an Abyssal Coffer (currency) row, including its HardMode variant.</summary>
    internal static bool IsCurrencyChest(string? path) =>
        path is not null && (path.EndsWith("Currency", StringComparison.Ordinal) || path.EndsWith("CurrencyHardMode", StringComparison.Ordinal));

    /// <summary>Whether a chest path is a Magic-tier non-final pit chest (<c>LeagueAbyss/ChestMagic*</c>).</summary>
    internal static bool IsMagicPitChest(string? path) =>
        path is not null && path.StartsWith("Metadata/Chests/LeagueAbyss/ChestMagic", StringComparison.Ordinal);

    /// <summary>Rolls the final pit's Greater Abyssal Trove reward row. The final pit uses the Rare tier (non-final pits
    /// use the Magic-tier <see cref="LesserChestFor"/> rows): the family's Rare Trove row (<c>__col7</c> weight 12) and
    /// the Greater Abyssal Coffer row (weight 18; HardMode replaces it with <c>FinalChestRareCurrencyHardMode</c>,
    /// weight 12, as the client's HardMode chest variant rows do). The generic FinalChestRare/Magic rows are not
    /// family-specific reward pools, and Abyssal Skitterlocks stay on the separate Skittering Darkness replacement
    /// (<c>RollSkitterlock</c>, 25% ESTIMATED) so scarabs cannot roll without that Atlas passive.</summary>
    internal static string RollFinalChest(Random rng, string family, bool hardMode) =>
        RollWeighted(rng, RewardChestFor(family),
            hardMode ? CurrencyChestHardModePath : CurrencyChestPath, CurrencyChestPath, hardMode);

    /// <summary>Rolls a campaign final pit's Magic-tier Abyssal Trove or Abyssal Coffer (<c>FinalChestMagic*</c>,
    /// HardMode currency variant when <paramref name="hardMode"/> is set).</summary>
    internal static string RollCampaignFinalChest(Random rng, string family, bool hardMode) =>
        RollWeighted(rng, LesserChestFor(family),
            hardMode ? MagicCurrencyChestHardModePath : MagicCurrencyChestPath, MagicCurrencyChestPath, hardMode);

    /// <summary>Rolls a campaign non-final pit's Magic-tier <c>AbyssPitChestBase</c> reward (<c>ChestMagic</c>,
    /// <c>ChestMagic&lt;Family&gt;</c>, or <c>ChestMagicCurrency[HardMode]</c>).</summary>
    internal static string RollCampaignPitChest(Random rng, string family, bool hardMode)
    {
        var familyChest = PitMagicChestFor(family);
        var candidates = new List<FinalReward>(3);
        if (FinalRow(PitMagicChestPath) is { } genericRow) candidates.Add(genericRow);
        if (FinalRow(familyChest) is { } familyRow) candidates.Add(familyRow);
        string currencyPath = hardMode ? PitMagicCurrencyChestHardModePath : PitMagicCurrencyChestPath;
        if (FinalRow(currencyPath) is { } currencyRow) candidates.Add(currencyRow);
        else if (hardMode && FinalRow(PitMagicCurrencyChestPath) is { } normalCurrency) candidates.Add(normalCurrency);
        int total = candidates.Sum(r => r.Weight);
        if (total <= 0) return FinalRow(familyChest) is not null ? familyChest : LesserChestFor(family);
        int pick = rng.Next(total);
        foreach (var row in candidates)
            if ((pick -= row.Weight) < 0) return row.Path;
        return familyChest;
    }

    static string RollWeighted(Random rng, string familyChest, string currencyPath,
        string normalCurrencyPath, bool hardMode)
    {
        var candidates = new List<FinalReward>(2);
        if (FinalRow(familyChest) is { } familyRow) candidates.Add(familyRow);
        if (FinalRow(currencyPath) is { } currencyRow) candidates.Add(currencyRow);
        else if (hardMode && FinalRow(normalCurrencyPath) is { } normalCurrency) candidates.Add(normalCurrency);
        int total = candidates.Sum(r => r.Weight);
        if (total <= 0) return familyChest;
        int pick = rng.Next(total);
        foreach (var row in candidates)
            if ((pick -= row.Weight) < 0) return row.Path;
        return familyChest;
    }

    public static bool IsScarabChest(string? path) => path is ScarabChest or LesserScarabChest;

    // KeywordPopups AbyssFactionUlaman/Amanamu/Kurgal specify jewellery/armour/weapons. Chests.dat
    // provides both tiers, with shared quantity and rarity mods within each tier.
    public static string RewardChestFor(string family) => Trove(family, "Rare");
    public static string LesserChestFor(string family) => Trove(family, "Magic");
    public static string PitMagicChestFor(string family) => "Metadata/Chests/LeagueAbyss/ChestMagic"
        + (family switch { "Lightless" => "Armour", "Blackblooded" => "Weapon", _ => "Jewellery" });
    static string Trove(string family, string tier) => "Metadata/Chests/LeagueAbyss/FinalChest" + tier
        + (family switch { "Lightless" => "Armour", "Blackblooded" => "Weapon", _ => "Jewellery" });

    public static int LesserChestQuantityPct { get; private set; }
    public static int LesserChestRarityPct { get; private set; }
    public static bool HasLesserChest { get; private set; }

    /// <summary>The plinth's two properties, both carrying the pit's entity id [capture 1/1].</summary>
    public static readonly uint[] PitPropertyKeys = [0x40f0fc9c, 0x7700c879];

    /// <summary>The crack's Positioned object_size is 3: a piece's cell needs clearance 3, size 2 for
    /// <c>AreaLayout.WalkableFor</c> (object_size − 1).</summary>
    public const int CrackSize = 2;

    /// <summary>The lattice: 125 world units between two pieces; a cell is 250/23 world units [capture 72/72].</summary>
    public const double Lattice = 125.0, Cell = 250.0 / 23.0;

    /// <summary>Up to 3 arms [data: MiscAnimated has the AbyssPit One / Two / Three shapes, no Four]; 13-16 pieces each
    /// [capture 13 13 14 16 16]; an arm shorter than 8 is dropped [ESTIMATE].</summary>
    public const int MaxArms = 3, ArmLenMin = 13, ArmLenMax = 16, ArmMin = 8;

    /// <summary>How far, in lattice steps, the pit may stand from the area's encounter spot: the plan keeps the point
    /// around it with the longest arms [ESTIMATE].</summary>
    public const int SiteRadius = 3;

    /// <summary>Each piece is created when a player comes this close to it, in cells [capture: the level 45 area's 46
    /// cracks and its pit were created one by one as the player walked up, at 241 to 283 cells (median 253) from the
    /// player's last known cell].</summary>
    public const double RevealDistance = 250;

    /// <summary>An arm starts closing when a monster dies this close to one of its pieces [capture: in the level 45 area the
    /// first arm closed after kills of monsters created 62, 75 and 85 cells from a piece, and a kill of one created 91
    /// away started none; the death cells are not in the capture, so 85 is an [ESTIMATE] inside that bracket], when a
    /// player walks onto/near an arm's start node (<see cref="StartNodeDistance"/>), or when another arm is closing and the
    /// player is this close to it [ESTIMATE: the three arms there started within 115 records of one another with the
    /// player 119 to 205 cells from their far ends; the capture has no clock to say more].</summary>
    public const double InfluenceDistance = 85, ArmNearDistance = 120, StartNodeDistance = 20;

    /// <summary>25 arm monsters per encounter [capture 25 and 25], 3-8 cells from their piece [capture 3.2 to 8.1].</summary>
    public const int ArmMonsters = 25;
    public const double ArmMonsterDistanceMin = 3, ArmMonsterDistanceMax = 8;

    /// <summary>A wave of 10-12 [capture 10, 12], 13-26 cells from the pit [capture]; its first monster is the family's
    /// elite (rare) with chance 0.5 [capture 1 of 2].</summary>
    public const int WaveMin = 10, WaveMax = 12;
    public const double WaveDistanceMin = 13, WaveDistanceMax = 26;
    public const double EliteChance = 0.5;

    /// <summary>The reward chest's walk-up size when its type has no row in the object types: the strongbox's [ESTIMATE;
    /// the capture's player opened it from 7 cells away, which says nothing of the size].</summary>
    public const int ChestSizeFallback = 2;

    /// <summary>The captures count 30 frames to the second; the encounter keeps its times in seconds: a piece closes a
    /// step every 16 frames, the wave's first monster comes 18 frames after the pit opens and the next every 4, the chest
    /// is ready 90 frames (3.000 s) after it appears [a 3.30 capture; the level 45 one counted 91], and its items come
    /// 10 frames after the lid's 0x1bd, then one per frame [3.30 capture, 4 chests].</summary>
    public const double Frame = 1.0 / 30;
    public const double CloseStepSeconds = 16 * Frame, WaveFirstSeconds = 18 * Frame, WaveEverySeconds = 4 * Frame,
        ChestReadySeconds = 90 * Frame;
    public const int ChestDropFrames = 10;

    /// <summary>Transitionable states [capture]: a crack is created open (8, with the 0x80 first-sight bit), closing
    /// 9 / 10 / 11; the pit is created closed (1), opens (2) and ends done (4); the chest is 2 once ready and 3 opened.</summary>
    public const byte CrackOpen = 8, CrackClosing1 = 9, CrackClosing2 = 10, CrackClosing3 = 11;
    public const byte PitClosed = 1, PitOpening = 2, PitDoneState = 4, ChestReadyState = 2, ChestOpenedState = 3;

    /// <summary>The crack shapes' MiscAnimated rows [data].</summary>
    public const string StraightOrthogonal = "AbyssStraightOrthogonal1", StraightDiagonal = "AbyssStraightDiagonal",
        Corner90Orthogonal = "AbyssCorner90Orthogonal", Corner90Diagonal = "AbyssCorner90Diagonal",
        Corner135 = "AbyssCorner135", Corner135Reverse = "AbyssCorner135Reverse",
        StartOrthogonal = "AbyssStartOrthogonal", StartDiagonal = "AbyssStartDiagonal";

    /// <summary>The pit shapes [data] and the arms they carry at rotation 0, as the 8 lattice directions (0 up,
    /// clockwise) [capture for TwoOrthogonal and ThreeOrthogonal, ESTIMATE for One and Two90].</summary>
    public static readonly (string Shape, int[] Arms)[] PitShapes =
        [("AbyssPitThreeOrthogonal", [0, 2, 4]), ("AbyssPitTwoOrthogonal", [0, 4]), ("AbyssPitTwo90", [0, 2]),
         ("AbyssPitOneOrthogonal", [0])];

    /// <summary>The families an encounter draws from: Pit and Lightless from the InvasionMonstersPerArea rows of the
    /// WorldAreas AbyssLeagueBoss and AbyssLeagueBoss2 (MonsterVarietiesKeys1 then Keys2, the last of Keys1 the elite)
    /// [data; the types the level 45 capture declared and created are the Pit family's, the level 61 capture's the
    /// Lightless family's]. Maps also draw Kurgal's Blackblooded from AbyssLeague's second group.</summary>
    public static IReadOnlyList<(string Name, string[] Regular, string Elite)> Families { get; private set; } = [];

    internal static IReadOnlyList<(string Name, string[] Regular, string Elite)> CampaignFamilies { get; private set; } = [];

    /// <summary>The MinimapIcons row of AbyssChestActive (the pit's icon once the chest is there) [data], or -1.</summary>
    public static int ChestIconRow { get; private set; } = -1;

    /// <summary>The wire ids (row + 1; 0: none) of the MinimapIcons rows AbyssPitActive / AbyssPitInactive /
    /// AbyssCrackActive / AbyssCrackInactive [ESTIMATE: from the MinimapIcons row names; shown while the piece is open, and once it has closed].</summary>
    public static ushort PitActiveIcon { get; private set; }
    public static ushort PitInactiveIcon { get; private set; }
    public static ushort CrackActiveIcon { get; private set; }
    public static ushort CrackInactiveIcon { get; private set; }

    /// <summary>The reward chest's item quantity, in percent more [data: its Chests row's mods, the stat
    /// <c>chest_item_quantity_+%</c> = 300, which makes 4 of the 1 it would drop; the capture's chest dropped 4], and
    /// whether the Chests table has the row.</summary>
    public static int ChestQuantityPct { get; private set; }

    /// <summary>The reward chest's item rarity, in percent increased [data: its Chests row's mods, the stat
    /// <c>chest_item_rarity_+%</c> = 25000, which is what makes the trove's items rare].</summary>
    public static int ChestRarityPct { get; private set; }
    public static bool HasRewardChest { get; private set; }

    /// <summary>The CoreLeagues row of Abyss (a bit of MapDisableLeagues), looked up by its Id.</summary>
    public static int LeagueRow { get; private set; } = LeagueChances.Abyss;

    /// <summary>The Environments row of LeagueAbyss (363), applied while an Abyss crack or pit is active.</summary>
    public static ushort EnvironmentRow { get; private set; } = 363;

    static Dictionary<string, uint> animRows = new(StringComparer.Ordinal);

    /// <summary>The MiscAnimated row of a shape, or 0 when the table has none (the crack is then drawn with its type's own
    /// model).</summary>
    public static uint AnimRow(string shape) => animRows.GetValueOrDefault(shape);

    public static string? PitModel(string shape) => animRows.TryGetValue(shape, out uint row)
        ? ClientTables.Table("MiscAnimated")[(int)row].TextOrNull("AOFile") : null;

    /// <summary>Reads the client tables (the module's LoadData).</summary>
    public static void LoadGameData()
    {
        var rows = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("MiscAnimated"))
            if (r.TextOrNull("Id") is { Length: > 0 } name) rows.TryAdd(name, (uint)r.Index);
        animRows = rows;
        ushort Wire(string id) => ClientTables.TableOrEmpty("MinimapIcons").FirstOrDefault(r => r.TextOrNull("Id") == id)
            is { Table: not null } row ? (ushort)(row.Index + 1) : (ushort)0;
        PitActiveIcon = Wire("AbyssPitActive");
        PitInactiveIcon = Wire("AbyssPitInactive");
        CrackActiveIcon = Wire("AbyssCrackActive");
        CrackInactiveIcon = Wire("AbyssCrackInactive");
        ChestIconRow = ClientTables.TableOrEmpty("MinimapIcons").FirstOrDefault(r => r.TextOrNull("Id") == "AbyssChestActive")
            is { Table: not null } icon ? icon.Index : -1;
        LeagueRow = ClientTables.TableOrEmpty("CoreLeagues").FirstOrDefault(r => r.TextOrNull("Id") == "Abyss") is { Table: not null } league
            ? league.Index : LeagueChances.Abyss;
        EnvironmentRow = ClientTables.TableOrEmpty("Environments").FirstOrDefault(r => r.TextOrNull("Id") == "LeagueAbyss") is { Table: not null } env
            ? (ushort)env.Index : (ushort)363;
        var chests = ClientTables.TableOrEmpty("Chests");
        // The client's IsHardmode column is true on all 14 FinalChest rows in 3.29.3d, so the Ruthless variant rows are
        // identified by their HardMode Id suffix (the Deepwater/Strongbox/Expedition chest convention). Load both
        // FinalChest* (final pit troves/coffers) and ChestMagic* (campaign non-final pit chests on AbyssPitChestBase).
        finalRewards = [.. chests.Where(row => row.TextOrNull("Id") is { } cid
                && (cid.StartsWith("Metadata/Chests/LeagueAbyss/FinalChest", StringComparison.Ordinal)
                    || cid.StartsWith("Metadata/Chests/LeagueAbyss/ChestMagic", StringComparison.Ordinal))
                && row.TextOrNull("InheritsFrom") is { Length: > 0 })
            .Select(row =>
            {
                string path = row.Text("Id")!;
                return new FinalReward(path, row.Text("InheritsFrom")!, Math.Max(0, row.IntOrNull("__col7") ?? 0),
                    StatOf(row, "chest_item_quantity_+%"), StatOf(row, "chest_item_rarity_+%"),
                    path.EndsWith("HardMode", StringComparison.Ordinal));
            })];
        var chest = chests.FirstOrDefault(r => r.TextOrNull("Id") == RewardChest);
        HasRewardChest = chest.Table is not null;
        ChestQuantityPct = HasRewardChest ? StatOf(chest, "chest_item_quantity_+%") : 0;
        ChestRarityPct = HasRewardChest ? StatOf(chest, "chest_item_rarity_+%") : 0;
        var scarabChest = chests.FirstOrDefault(r => r.TextOrNull("Id") == ScarabChest);
        HasScarabChest = scarabChest.Table is not null;
        ScarabChestQuantityPct = HasScarabChest ? StatOf(scarabChest, "chest_item_quantity_+%") : 0;
        var lesserScarab = chests.FirstOrDefault(r => r.TextOrNull("Id") == LesserScarabChest);
        HasLesserScarabChest = lesserScarab.Table is not null;
        LesserScarabChestQuantityPct = HasLesserScarabChest ? StatOf(lesserScarab, "chest_item_quantity_+%") : 0;
        var lesser = chests.FirstOrDefault(r => r.TextOrNull("Id") == LesserChestFor("Pit"));
        HasLesserChest = lesser.Table is not null;
        LesserChestQuantityPct = HasLesserChest ? StatOf(lesser, "chest_item_quantity_+%") : 0;
        LesserChestRarityPct = HasLesserChest ? StatOf(lesser, "chest_item_rarity_+%") : 0;
        Families = LoadFamilies();
        CampaignFamilies = [.. Families.Where(f => f.Name != "Blackblooded")];
    }

    static int StatOf(ClientRow chest, string statId)
    {
        var mods = ClientTables.TableOrEmpty("Mods");
        var stats = ClientTables.TableOrEmpty("Stats");
        int total = 0;
        foreach (int key in Keys(chest, "ModsKeys"))
            if (mods.Row(key) is { } mod && mod.IntOrNull("StatsKey1") is int stat
                && stats.Row(stat)?.TextOrNull("Id") == statId)
                total += mod.IntOrNull("Stat1Min") ?? 0;
        return total;
    }

    static List<(string Name, string[] Regular, string Elite)> LoadFamilies()
    {
        var families = new List<(string, string[], string)>();
        var wanted = new Dictionary<int, string>();
        foreach (var r in ClientTables.TableOrEmpty("WorldAreas"))
            if (r.TextOrNull("Id") switch { "AbyssLeagueBoss" => "Pit", "AbyssLeagueBoss2" => "Lightless", "AbyssLeague" => "Blackblooded", _ => null } is { } name)
                wanted[r.Index] = name;
        foreach (var r in ClientTables.TableOrEmpty("InvasionMonstersPerArea"))
        {
            if (r.IntOrNull("WorldAreasKey") is not int world || !wanted.TryGetValue(world, out string? family)) continue;
            var first = Keys(r, "MonsterVarietiesKeys1");
            var second = Keys(r, "MonsterVarietiesKeys2");
            if (family == "Blackblooded")
            {
                // InvasionMonstersPerArea 385 Keys2 contains Blisterboil, Cretin and Proboscite.
                // [ESTIMATE] The non-Deepwater Blackblooded Tarhulk fills the elite slot.
                string[] followers = [.. second.Select(row => Monsters.Find(row.ToString()))
                    .Where(v => v is { Supported: true }).Select(v => v!.Id)];
                if (followers.Length != 0 && Monsters.Find("Metadata/Monsters/AbyssTwoLeague/Tarhulk") is { Supported: true } tarhulk)
                    families.Add((family, followers, tarhulk.Id));
                continue;
            }
            if (first.Length == 0) continue;
            string[] regular = [.. first[..^1].Concat(second).Select(row => Monsters.Find(row.ToString())?.Id).OfType<string>()];
            if (regular.Length > 0 && Monsters.Find(first[^1].ToString())?.Id is { } elite) families.Add((family, regular, elite));
        }
        return families;
    }

    static int[] Keys(ClientRow row, string column) => row.Has(column) && !row.IsNull(column) ? row.Ints(column) : [];
}

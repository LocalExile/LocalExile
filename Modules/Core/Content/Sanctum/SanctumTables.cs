using GameServer.Core;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// The Forbidden Sanctum's own client tables, and the numbers of its Resolve. Every value says where it comes from:
/// a row of <c>data/client.db</c> (3.29.3c), the game's wiki, an estimate where neither gives a rule, or a
/// question nothing here answers.
/// <para>
/// The tables are read by name from client.db, not from a JSON copy:
/// SanctumPersistentEffects (129 rows: the afflictions, boons and pacts), SanctumPersistentEffectCategories (8 rows,
/// whose own <c>Curse</c> / <c>Boon</c> columns say which category is which), SanctumFloors (4), SanctumRooms (78 room
/// tiles) and SanctumRoomTypes (19), SanctumDeferredRewards (243 rows: the floor-end and final-boss reward
/// rows) and SanctumDeferredRewardCategories (37 rows: what each reward category names). The tables are read live
/// so the rooms, floors and bosses are this build's rows.
/// </para>
/// </summary>
public static class SanctumTables
{
    /// <summary>The character's Resolve at the start of a run, and the highest a run can reach. The wiki gives 300
    /// and 1000 (the Wayback wiki). Nothing in the client tables carries either.</summary>
    public const int MaxResolve = 300;
    public const int SoftCapResolve = 1000;

    /// <summary>The anchors of the three Resolve defences: Mitigation (Armour) and Avoidance (Evasion) reach 40 at
    /// about 3M Armour / Evasion, and the Aegis reaches its own cap at about 160k maximum Energy Shield. The anchors
    /// are the wiki's; the Mitigation and Avoidance caps are the wiki's too, the Aegis's is the client's own
    /// (<see cref="AegisCap"/>).</summary>
    public const double MitigationAt = 3_000_000, AvoidanceAt = 3_000_000, AegisAt = 160_000;
    public const double MitigationCap = 40, AvoidanceCap = 40;

    /// <summary>
    /// The most of a hit's Resolve loss the Aegis may take, as a percent of it: <b>50</b> -- the client's own
    /// stat text, Stats row 18796 <c>sanctum_damage_aegis_max_absorption</c>, which client.db
    /// SanctumDefenceIcons row 2 (ResolveEnergyShield) names: "Up to 50% of Resolve loss from Enemy Hits is removed
    /// from the Aegis before Resolve or Inspiration / Aegis is broken when any Resolve is lost from Enemy Hits /
    /// Aegis is instantly restored after 4 seconds of no Resolve being lost / Resolve Aegis scales with your maximum
    /// Energy Shield".
    /// <para>
    /// The Aegis reaches this cap at about 160k maximum Energy Shield and takes less below it:
    /// <see cref="SanctumResolve.Aegis"/> is still the log curve of <see cref="AegisAt"/>.
    /// </para>
    /// </summary>
    public const double AegisCap = 50;

    /// <summary>How many rooms a floor's run has. The wiki gives "8 rooms picked (seeded) from that floor's tiles",
    /// and the 78 rows are tile variants across 4 floors x 8 rooms. No client table carries the 8, and which 8 tiles
    /// the game picks, in which order, is unknown (the client builds the floor graph from what the server sends).</summary>
    public const int RoomsPerFloor = 8;

    /// <summary>
    /// THE PACTS: a Deal room offers them while <see cref="OfferPacts"/> is on (below). The offer is the list itself:
    /// the player takes one when a choice window exists -- no window is built here, and no capture carries one. A pact
    /// is taken by choice, and its curse half applies to the whole run through
    /// <see cref="SanctumEncounter.PlayerStatSources"/>.
    /// <list type="bullet">
    /// <item>From the client tables: SanctumPersistentEffects has 6 rows of category 5 (Pact), the only rows carrying
    /// BOTH a BoonDesc and a CurseDesc (Pyrrhic, Doubling, Apex, Austerity, Indomitable and Dauntless Pact), and
    /// SanctumRoomTypes row 11 (Deal) describes itself "Contains Accursed Pact".</item>
    /// </list>
    /// </summary>
    /// <summary>Whether a Deal room offers the pacts: the <c>sanctum_pacts</c> world setting, read from
    /// <c>SystemSettings</c> when the module loads; on when the key is absent. The official game offers the
    /// pacts, so the default is on.</summary>
    public static bool OfferPacts { get; private set; } = true;

    /// <summary>
    /// THE DEFERRED REWARDS: a floor's end grants one while <see cref="OfferDeferredRewards"/> is on (below).
    /// The grant is the row itself: a SanctumDeferredRewards row of DeferralCategory 6
    /// (SanctumPersistentEffectCategories row 6, "DeferredRewardFloorBoss" / "End of Floor Offers") whose
    /// RewardCategory names a SanctumDeferredRewardCategories row, whose Item is the BaseItemTypes row of the
    /// currency it grants, in the row's Count. The 129 rows of DeferralCategory 7 ("End of Sanctum Offers") are
    /// the final boss's, not the floor's, and are not granted here.
    /// </summary>
    public const int FloorRewardCategory = 6;
    /// <summary>Whether a floor's end grants a deferred reward: the <c>sanctum_deferred_rewards</c> world
    /// setting, read from <c>SystemSettings</c> when the module loads (same rule as <see cref="OfferPacts"/>).
    /// The official game grants one, so the default is on.</summary>
    public static bool OfferDeferredRewards { get; private set; } = true;

    /// <summary>One SanctumPersistentEffects row. The client tables carry 129 rows: the stats are Stats.dat rows, whose
    /// player-stat key is the row + 1 (ShrineTables' "StatsKeys as client keys, Stats.dat row + 1").</summary>
    public sealed record Effect(int Row, string Id, string Name, int Category, IReadOnlyList<int> Stats,
        IReadOnlyList<int> Values, string BoonDesc, string CurseDesc, ushort Hash16);

    /// <summary>One SanctumPersistentEffectCategories row. The client tables carry 8 rows: <c>Curse</c> and <c>Boon</c>
    /// are the table's own flags -- 1 MinorCurse and 3 MajorCurse carry Curse, 2 MinorBoon and 4 MajorBoon carry Boon,
    /// 5 Pact carries neither, and 6 / 7 (the deferred rewards) carry Deferral and have no effect rows at all.</summary>
    public sealed record Category(int Row, string Id, string Name, bool Curse, bool Boon, bool Deferral);

    /// <summary>One SanctumRoomTypes row. The client tables carry 19 rows. <paramref name="Encounter"/> is the row
    /// having a QuestFlagEnter: the 9 fought room types (Explore, Arena, Lair, Maze, Gauntlet, Miniboss, Vault, Puzzle,
    /// Boss), against the 10 reward ones (Merchant .. Final), which have none.</summary>
    public sealed record RoomType(int Row, string Id, string Description, bool Encounter);

    /// <summary>One SanctumRooms row: a room TILE of a floor. The client tables carry 78 rows (Cellar 20, Vaults 19,
    /// Nave 19, Crypt 20). Three of the 19 room types have no tile in any floor: 3 Maze, 6 Vault and 7 Puzzle
    /// (5 Miniboss has one tile per floor, and 6 is Vault). Whether a type without a tile can appear at all is unknown.</summary>
    public sealed record Room(int Row, string Id, int Type, int Floor, string Arm);

    /// <summary>One SanctumFloors row. The client tables carry 4 rows: <paramref name="AreaId"/> is the WorldAreas row
    /// its Area column names (SanctumCellar 1904, SanctumVaults 1905, SanctumNave 1906, SanctumCrypt 1907 on 3.29.3c),
    /// and <paramref name="BossPaths"/> the MonsterVarieties its Description names (below).</summary>
    public sealed record Floor(int Row, string Id, string AreaId, string Description, IReadOnlyList<string> BossPaths);

    /// <summary>One SanctumDeferredRewards row. The client tables carry 243 rows: <paramref name="DeferralCategory"/>
    /// is a SanctumPersistentEffectCategories row (6 End of Floor Offers, 7 End of Sanctum Offers),
    /// <paramref name="RewardCategory"/> a SanctumDeferredRewardCategories row, <paramref name="Count"/> how
    /// many of the category's item the reward grants.</summary>
    public sealed record DeferredReward(int Row, string Id, int DeferralCategory, int RewardCategory, int Count);

    /// <summary>One SanctumDeferredRewardCategories row. The client tables carry 37 rows: <paramref name="Item"/> is
    /// the BaseItemTypes row of the currency (or stack) the category names -- every one of the 37 resolves, and
    /// every floor row's Count fits its item's CurrencyItems StackSize in one stack.</summary>
    public sealed record DeferredRewardCategory(int Row, int Item, string NamePlural, string ScriptReward);

    /// <summary>Where the Sanctum's own monsters live in MonsterVarieties. The client tables name 10 guards
    /// (Guards/Guard1 .. Guard10, "Deathly Archmage" .. "Azure Assassin"; the Guards rows that are daemons, relics,
    /// mines or mirror images are not guards and are left out), the fodder, the hazards and the bosses.</summary>
    public const string GuardPrefix = "Metadata/Monsters/LeagueSanctum/Guards/Guard";
    public const string BossPrefix = "Metadata/Monsters/LeagueSanctum/Boss/";
    public const string FodderPrefix = "Metadata/Monsters/LeagueSanctum/Fodder/";

    /// <summary>Builds this class's game data at startup (its module's LoadData), not on first use.</summary>
    /// <summary>A Sanctum on/off switch from <c>SystemSettings</c>: on when the key is absent.</summary>
    internal static bool ReadSwitch(string key) =>
        SystemSettings.Default.Values.TryGetValue(key, out var value)
            ? value != 0
            : true;

    public static void LoadGameData()
    {
        OfferPacts = ReadSwitch("sanctum_pacts");
        OfferDeferredRewards = ReadSwitch("sanctum_deferred_rewards");
        CategoriesData = LoadCategories();
        EffectsData = LoadEffects();
        RoomTypesData = LoadRoomTypes();
        RoomsData = LoadRooms();
        FloorsData = LoadFloors();
        DeferredRewardsData = LoadDeferredRewards();
        DeferredRewardCategoriesData = LoadDeferredRewardCategories();
    }

    static IReadOnlyList<Category> CategoriesData = default!;
    static IReadOnlyList<Effect> EffectsData = default!;
    static IReadOnlyList<RoomType> RoomTypesData = default!;
    static IReadOnlyList<Room> RoomsData = default!;
    static IReadOnlyList<Floor> FloorsData = default!;
    static IReadOnlyList<DeferredReward> DeferredRewardsData = default!;
    static IReadOnlyList<DeferredRewardCategory> DeferredRewardCategoriesData = default!;

    public static IReadOnlyList<Category> Categories => CategoriesData;
    public static IReadOnlyList<Effect> Effects => EffectsData;
    public static IReadOnlyList<RoomType> RoomTypes => RoomTypesData;
    public static IReadOnlyList<Room> Rooms => RoomsData;
    public static IReadOnlyList<Floor> Floors => FloorsData;
    public static IReadOnlyList<DeferredReward> DeferredRewards => DeferredRewardsData;
    public static IReadOnlyList<DeferredRewardCategory> DeferredRewardCategories => DeferredRewardCategoriesData;

    /// <summary>The 59 boon rows: the effects whose category carries the table's own Boon flag (44 Minor + 15 Major).</summary>
    public static IReadOnlyList<Effect> Boons => [.. Effects.Where(e => CategoryOf(e) is { Boon: true })];

    /// <summary>The 64 affliction rows: the effects whose category carries the table's own Curse flag (42 Minor + 22 Major).</summary>
    public static IReadOnlyList<Effect> Curses => [.. Effects.Where(e => CategoryOf(e) is { Curse: true })];

    /// <summary>The 6 pact rows: the category the table names Pact, which carries neither Curse nor Boon. Offered
    /// only if <see cref="OfferPacts"/>.</summary>
    public static IReadOnlyList<Effect> Pacts =>
        [.. Effects.Where(e => CategoryOf(e) is { Curse: false, Boon: false, Deferral: false } c
            && c.Id.Equals("Pact", StringComparison.OrdinalIgnoreCase))];

    /// <summary>The floor-end reward rows: the SanctumDeferredRewards rows of DeferralCategory 6 (End of Floor
    /// Offers), 114 of the 243 rows.</summary>
    public static IReadOnlyList<DeferredReward> FloorRewards =>
        [.. DeferredRewards.Where(r => r.DeferralCategory == FloorRewardCategory)];

    public static DeferredRewardCategory? CategoryOf(DeferredReward reward) =>
        DeferredRewardCategories.FirstOrDefault(c => c.Row == reward.RewardCategory);

    public static Category? CategoryOf(Effect effect) =>
        Categories.FirstOrDefault(c => c.Row == effect.Category);

    /// <summary>An effect by its Id or its displayed Name (two rows share the name "Death Toll", so the Id wins).</summary>
    public static Effect? FindEffect(string name) =>
        Effects.FirstOrDefault(e => e.Id.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? Effects.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A floor by its Id (Cellar, Vaults, Nave, Crypt), by its index, or by the WorldAreas id of its own
    /// area. Null when nothing matches.</summary>
    public static Floor? FindFloor(string name)
    {
        if (int.TryParse(name, out int index))
            return Floors.FirstOrDefault(f => f.Row == index);
        return Floors.FirstOrDefault(f => f.Id.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? Floors.FirstOrDefault(f => f.AreaId.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The room tiles of one floor, in table order.</summary>
    public static IReadOnlyList<Room> RoomsOf(int floor) => [.. Rooms.Where(r => r.Floor == floor)];

    public static RoomType? TypeOf(Room room) => RoomTypes.FirstOrDefault(t => t.Row == room.Type);

    /// <summary>
    /// One floor's run: <see cref="RoomsPerFloor"/> of its tiles, drawn without repetition from
    /// <paramref name="rng"/>. That is estimated to be what the game's floor graph does ("8 rooms picked (seeded)
    /// from that floor's tiles"), and no more: which tiles the game picks, their order, and the airlocks between
    /// them (SanctumAirlocks, 12 rows) are not yet captured, so no order is imposed -- not even the Boss tile last.
    /// </summary>
    public static IReadOnlyList<Room> FloorPlan(int floor, Random rng)
    {
        var pool = RoomsOf(floor).ToList();
        var picked = new List<Room>();
        for (int i = 0; i < RoomsPerFloor && pool.Count > 0; i++)
        {
            int at = rng.Next(pool.Count);
            picked.Add(pool[at]);
            pool.RemoveAt(at);
        }
        return picked;
    }

    /// <summary>The guard varieties a fought room can hold: the 10 Guard rows this server can create. From the client
    /// tables, the MonsterVarieties ids; which guard the game puts in which room is unknown.</summary>
    public static IReadOnlyList<MonsterCatalog.Variety> Guards() =>
        [.. global::Game.Monsters.All.Where(v => v.Supported && IsGuard(v.Id))];

    static bool IsGuard(string id)
    {
        if (!id.StartsWith(GuardPrefix, StringComparison.Ordinal)) return false;
        string tail = id[GuardPrefix.Length..].TrimEnd('_');
        return tail.Length > 0 && tail.All(char.IsAsciiDigit);
    }

    /// <summary>The boss varieties of a floor, as its own Description names them: the Boss rows whose Name the
    /// Description contains (Cellar "Contains Varakath, the Waxen", Nave "Contains Xenathar, Templar Reaper", Crypt
    /// "Contains Lycia, Unholy Heretic"), else those whose name before the comma it names as a word (Vaults "Contains
    /// Braom and Uzar, the Experiments" -> both "Braom, the First Experiment" and "Uzar, the Second Experiment").
    /// From the two client tables alone; no capture of a Sanctum boss exists.</summary>
    public static IReadOnlyList<string> BossesIn(string description)
    {
        var bosses = global::Game.Monsters.All
            .Where(v => v.Id.StartsWith(BossPrefix, StringComparison.Ordinal)
                && !v.Id.StartsWith(BossPrefix + "Objects/", StringComparison.Ordinal)
                && v.Name.Length > 0)
            .ToList();
        var exact = bosses.Where(v => description.Contains(v.Name, StringComparison.Ordinal)).ToList();
        if (exact.Count > 0) return [.. exact.Select(v => v.Id)];
        var first = bosses
            .Where(v => v.Name.Split(',')[0] is { Length: > 0 } head
                && description.Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries)
                    .Any(w => w.Equals(head, StringComparison.Ordinal)))
            .ToList();
        return [.. first.Select(v => v.Id)];
    }

    /// <summary>The Sanctum's own life scaling at a level: the greatest row of SanctumLifeScalingPerLevel (55 rows,
    /// -76 at level 1 to +510 at 100) or SanctumFodderLifeScalingPerLevel (91 rows, +320 to +2280) whose Level is at
    /// most <paramref name="level"/>. Read and reported from the client tables; NOT applied -- no measured chain turns
    /// a Sanctum monster's base life into a captured number (the Mercenary rule), and the two tables' levels are not
    /// contiguous, so a level between rows would be this code's own interpolation.</summary>
    public static int? MoreLife(int level, bool fodder)
    {
        int? best = null;
        int bestLevel = int.MinValue;
        foreach (var r in ClientTables.TableOrEmpty(fodder ? "SanctumFodderLifeScalingPerLevel" : "SanctumLifeScalingPerLevel"))
            if (r.IntOrNull("Level") is int l && l <= level && l > bestLevel && r.IntOrNull("MoreLife") is int more)
                (best, bestLevel) = (more, l);
        return best;
    }

    static IReadOnlyList<Category> LoadCategories()
    {
        var rows = new List<Category>();
        foreach (var r in ClientTables.TableOrEmpty("SanctumPersistentEffectCategories"))
            rows.Add(new Category(r.Index, r.TextOrNull("Id") ?? "", r.TextOrNull("Name") ?? "",
                r.IntOrNull("Curse") is int curse && curse != 0, r.IntOrNull("Boon") is int boon && boon != 0,
                r.IntOrNull("Deferral") is int deferral && deferral != 0));
        return rows;
    }

    static IReadOnlyList<Effect> LoadEffects()
    {
        var rows = new List<Effect>();
        foreach (var r in ClientTables.TableOrEmpty("SanctumPersistentEffects"))
            rows.Add(new Effect(r.Index, r.TextOrNull("Id") ?? "", r.TextOrNull("Name") ?? "",
                r.IntOrNull("EffectCategory") ?? 0, r.Ints("Stats"), r.Ints("StatValues"),
                r.TextOrNull("BoonDesc") ?? "", r.TextOrNull("CurseDesc") ?? "",
                (ushort)(r.IntOrNull("HASH16") ?? 0)));
        return rows;
    }

    static IReadOnlyList<RoomType> LoadRoomTypes()
    {
        var rows = new List<RoomType>();
        foreach (var r in ClientTables.TableOrEmpty("SanctumRoomTypes"))
            rows.Add(new RoomType(r.Index, r.TextOrNull("Id") ?? "", r.TextOrNull("Description") ?? "",
                r.IntOrNull("QuestFlagEnter") is not null));
        return rows;
    }

    static IReadOnlyList<Room> LoadRooms()
    {
        var rows = new List<Room>();
        foreach (var r in ClientTables.TableOrEmpty("SanctumRooms"))
            rows.Add(new Room(r.Index, r.TextOrNull("Id") ?? "", r.IntOrNull("RoomType") ?? -1,
                r.IntOrNull("Floor") ?? -1, r.TextOrNull("ArmFile") ?? ""));
        return rows;
    }

    static IReadOnlyList<Floor> LoadFloors()
    {
        var areas = new Dictionary<int, string>();
        foreach (var r in ClientTables.TableOrEmpty("WorldAreas"))
            if (r.TextOrNull("Id") is { Length: > 0 } id) areas[r.Index] = id;
        var rows = new List<Floor>();
        foreach (var r in ClientTables.TableOrEmpty("SanctumFloors"))
        {
            string description = r.TextOrNull("Description") ?? "";
            rows.Add(new Floor(r.Index, r.TextOrNull("Id") ?? "",
                r.IntOrNull("Area") is int area ? areas.GetValueOrDefault(area, "") : "",
                description, BossesIn(description)));
        }
        return rows;
    }

    static IReadOnlyList<DeferredReward> LoadDeferredRewards()
    {
        var rows = new List<DeferredReward>();
        foreach (var r in ClientTables.TableOrEmpty("SanctumDeferredRewards"))
            rows.Add(new DeferredReward(r.Index, r.TextOrNull("Id") ?? "",
                r.IntOrNull("DeferralCategory") ?? 0, r.IntOrNull("RewardCategory") ?? -1,
                r.IntOrNull("Count") ?? 0));
        return rows;
    }

    static IReadOnlyList<DeferredRewardCategory> LoadDeferredRewardCategories()
    {
        var rows = new List<DeferredRewardCategory>();
        foreach (var r in ClientTables.TableOrEmpty("SanctumDeferredRewardCategories"))
            rows.Add(new DeferredRewardCategory(r.Index, r.IntOrNull("Item") ?? -1,
                r.TextOrNull("NamePlural") ?? "", r.TextOrNull("ScriptReward") ?? ""));
        return rows;
    }
}

using System.Reflection;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

/// <summary>Every persisted property on <see cref="CharacterSaves.SavedItem"/>, <see cref="CharacterSaves.Save"/>,
/// <see cref="AccountStash.Save"/> and <see cref="AccountStash.SavedTab"/> must survive a <see cref="SaveRows"/> SQLite
/// round-trip. Adding a new property to one of these records without wiring it into <see cref="SaveRows"/> (and its SQL
/// schema) fails this test with the unmapped property name.</summary>
public sealed class SaveRowsRoundTripTests : IDisposable
{
    static readonly HashSet<string> SavedItemExcluded =
    [
        // Persisted by AccountStash in stash_module_data ("stash.item_notes"), not as an items table column.
        nameof(CharacterSaves.SavedItem.Note),
    ];

    static readonly HashSet<string> SavedTabExcluded =
    [
        // Persisted per tab via SaveRows.WriteStashTab / LoadStashTab rather than stash_tab_headers.
        nameof(AccountStash.SavedTab.Items),
        // Persisted by AccountStash in stash_module_data ("stash.public_tabs").
        nameof(AccountStash.SavedTab.Public),
    ];

    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public void SaveRows_persists_every_public_property_of_saved_records()
    {
        TestEnvironment.OpenOwnSaves("saverows-roundtrip");

        var gem = new CharacterSaves.SavedItem(0x11112222u, ItemLevel: 20, Quality: 12, StackSize: 1, GemExperience: 54321);
        var original = new CharacterSaves.SavedItem(0x22223333u, ItemLevel: 50, Rarity: ItemRarity.Magic);
        var donor = new CharacterSaves.SavedItem(0x33334444u, ItemLevel: 60, Rarity: ItemRarity.Unique, Visual: 77);
        var fullItem = new CharacterSaves.SavedItem(
            Type: 0x44445555u,
            ItemLevel: 84,
            Quality: 20,
            Charges: 30,
            StackSize: 5,
            Sockets: [new(SocketColour.Red, gem), new(SocketColour.Blue)],
            Links: [2],
            GemExperience: 99999,
            Rarity: ItemRarity.Rare,
            Identified: false,
            Mods: [new("Strength1", ModSection.Explicit, [42])],
            Name: [101u, 202u],
            GemVariant: 1,
            Corrupted: true,
            Fractured: 1,
            Mirrored: true,
            GemFlags: 3,
            Visual: 88,
            DefenceBaseRoll: 17,
            Influences: ItemInfluence.Shaper | ItemInfluence.Elder,
            Split: true,
            Synthesised: true,
            Foreseeing: true,
            ForeseeSeed: 0x12345678u,
            AlternateQualityType: 2,
            OriginalItem: original,
            Vestigial: true,
            HeistBlueprint: new HeistBlueprintState(777u, 83, 1, true, [new HeistWing(true, [new HeistJob(1, 5)], [2], [new HeistRoom(3, true)])]))
        {
            SkinTransferSource = donor,
            MemoryStrands = 45,
            Intangibility = 2,
            RequiredLevel = 68,
            RelicStyle = 4,
            ScryingAreaHash = 0x4321,
            Chart = new ChartData(81, 2, 7),
            RitualEncounter = new RitualEncounterData(82, 0x1357, [new RitualEncounterMonster(0x2468, 3)]),
            IncursionTemple = new IncursionTempleData(80u, [1, 2], 0xFFu),
            UltimatumTrial = new UltimatumTrialData(83, 0x1234, 0x5678, [0x1111, 0x2222], 4, 0x12345678, 0x87654321),
            ExpeditionSaga = new ExpeditionSagaData(83, [new ExpeditionSagaArea(0x3344, 2, 1, [])]),
            BrequelFruitLevel = 79u,
            Foulborn = true,
            MercenaryContract = new MercenaryContractData(
                new InstanceMercenaries.MercenaryBaseRecord(0x5566, 75, 11u, 22u, 33, [new(44, [55])]), 1),
            MercenaryLocked = true,
            CustomName = "RoundTripBlade",
            SkillBarGemId = Guid.Parse("0123456789abcdef0123456789abcdef"),
            ContentData = new Dictionary<string, string> { ["k"] = "v" },
            MapKey = new MapKeyData(123u, 456, 7),
            SupportGemIndex = 42,
        };

        var startWeapon = new CharacterSaves.SavedItem(0x55556666u, ItemLevel: 2);
        var tutSkill = new CharacterSaves.SavedItem(0x66667777u, ItemLevel: 1);
        var tutSupport = new CharacterSaves.SavedItem(0x77778888u, ItemLevel: 1);
        using var unknownDoc = JsonDocument.Parse("{\"futureField\":123}");
        var unknownMap = new Dictionary<string, JsonElement> { ["futureField"] = unknownDoc.RootElement.GetProperty("futureField").Clone() };
        using var delveDoc = JsonDocument.Parse("{\"depth\":42}");

        var writtenChar = new CharacterSaves.Save(
            Inventories: new Dictionary<byte, List<CharacterSaves.SavedPlacement>> { [1] = [new(7u, 2, 3, fullItem)] },
            SkillBar: new Dictionary<int, string> { [0] = "Action/Move" },
            Experience: 123456u,
            Passives: [10, 20],
            Waypoints: ["1_1_1"],
            Visited: ["1_1_1", "1_1_2"],
            QuestFlags: ["flag_a"],
            ExtraPassivePoints: 3,
            MasteryEffects: new Dictionary<ushort, ushort> { [100] = 200 },
            Gold: 9876u,
            RefundPoints: 4,
            StartWeapon: startWeapon,
            PortalCosmetic: 12,
            Cosmetics: new Dictionary<byte, CharacterSaves.SavedCosmetic> { [1] = new(10u, 2, 0xCAFEu) },
            SkillCosmetics: new Dictionary<string, CharacterSaves.SavedCosmetic> { ["fireball"] = new(20u, 1, 0xBEEFu) },
            ActiveAuras: ["aura_a"],
            PetrifiedBlood: true,
            SelectedHideout: "HideoutCoastal",
            Tutorial: new CharacterSaves.OpeningTutorial(tutSkill, tutSupport, true, true, true, true, true, "tut_1", true, true),
            MainAscendancy: new AscendancyProgress(
                new AscendancyIdentity(AscendancyFamily.Normal, "Necromancer", "3.29") { Unknown = unknownMap },
                [501, 502],
                ["lab_normal"])
            { Unknown = unknownMap },
            Descendancy: 2,
            DescendancyNodes: [601],
            HideoutPlacements: new Dictionary<string, Dictionary<string, HideoutPlacement>>
            {
                ["HideoutCoastal"] = new() { ["doodad_1"] = new(10, 20, 1.5f) },
            },
            MonsterStatues: new Dictionary<string, List<CharacterSaves.SavedMonsterStatue>>
            {
                ["HideoutCoastal"] = [new(11, 22, 0.5f, 0x1234, 125, 3)],
            },
            Life: 450u,
            Mana: 180u,
            VitalsOwner: new CharacterSaves.VitalsSession(
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                Guid.Parse("22222222-2222-2222-2222-222222222222"),
                Retired: true),
            ClusterPassives: [701],
            Sulphite: 500,
            Tattoos: new Dictionary<ushort, string> { [10] = "tattoo_str" },
            TattooKeystones: new Dictionary<ushort, ushort> { [11] = 22 },
            AtlasPassivePresets: [[1, 2], [3]],
            AtlasPassivePoints: 15,
            SelectedAtlasLayout: "preset_2",
            ModuleData: new Dictionary<string, string> { ["mod.key"] = "mod.val" },
            QuestRefundsCredited: ["q_refund_1"],
            PantheonMajor: "TheBrineKing",
            PantheonMinor: "Abberath",
            AttackInPlaceSlots: 0x05,
            SkillBarMask52: 0x0A,
            Stance: "Blood")
        {
            KilledVarieties = ["ZombieBossExtract"],
            Unknown = unknownMap,
        };

        var writtenTab = new AccountStash.SavedTab(
            Name: "TabOne", Type: 1, R: 10, G: 20, B: 30, Items: [],
            Affinities: 0x12u, Position: 3, Colour: 0x112233u, UniqueCategory: 0x4455667788UL, Parent: 2, Hidden: true);
        var writtenStash = new AccountStash.Save(
            Tabs: [writtenTab],
            LastTab: 1,
            NextItemId: AccountStash.FirstItemId + 55u,
            Gold: 54321u,
            Delve: delveDoc.RootElement.Clone(),
            ModuleData: new Dictionary<string, string> { ["stash.key"] = "stash.val" },
            LeagueQuestFlags: [101, 202])
        {
            Unknown = unknownMap,
        };

        SaveRows.WriteCharacter(Saves.Db, "RoundTripHero", writtenChar);
        SaveRows.WriteStash(Saves.Db, "RoundTripAccount", writtenStash);
        SaveRows.WriteStashTab(Saves.Db, "RoundTripAccount", 0, [new(9u, 1, 2, fullItem)]);

        var readChar = SaveRows.LoadCharacter(Saves.Db, "RoundTripHero");
        Assert.NotNull(readChar);
        var itemDefaults = new CharacterSaves.SavedItem(0);
        // The item and tab first: their failure names the property, the owning record's only names the list.
        AssertEveryPropertyRoundTripped(fullItem, readChar!.Inventories[1][0].Item, itemDefaults, SavedItemExcluded);
        AssertEveryPropertyRoundTripped(writtenChar, readChar, new([]), []);

        var readStash = SaveRows.LoadStash(Saves.Db, "RoundTripAccount");
        Assert.NotNull(readStash);
        AssertEveryPropertyRoundTripped(writtenTab, readStash!.Tabs[0], new("", 0, 0, 0, 0, []), SavedTabExcluded);
        AssertEveryPropertyRoundTripped(writtenStash, readStash, new([]), []);

        var readTabItems = SaveRows.LoadStashTab(Saves.Db, "RoundTripAccount", 0);
        Assert.NotNull(readTabItems);
        AssertEveryPropertyRoundTripped(fullItem, Assert.Single(readTabItems!).Item, itemDefaults, SavedItemExcluded);
    }

    static void AssertEveryPropertyRoundTripped<T>(T written, T read, T defaults, HashSet<string> excluded)
    {
        var opts = CharacterSaves.Opts;
        foreach (var prop in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length != 0 || excluded.Contains(prop.Name))
                continue;

            string expectedJson = JsonSerializer.Serialize(prop.GetValue(written), prop.PropertyType, opts);
            string defaultJson = JsonSerializer.Serialize(prop.GetValue(defaults), prop.PropertyType, opts);
            Assert.True(expectedJson != defaultJson,
                $"{typeof(T).Name}.{prop.Name} matches the record default. Give the fixture a different value.");

            string actualJson = JsonSerializer.Serialize(prop.GetValue(read), prop.PropertyType, opts);
            Assert.True(expectedJson == actualJson,
                $"{typeof(T).Name}.{prop.Name} did not round-trip through SaveRows.\n" +
                $"  Written: {expectedJson}\n  Read:    {actualJson}");
        }
    }
}

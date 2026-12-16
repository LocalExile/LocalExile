using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Saves;
using GameServer.Core.World;
using GameServer.Storage;

/// <summary>
/// A character's saved state: its items per inventory (Inventories.dat row), its skill bar and its progress, one row per
/// character in the save database (<see cref="Saves"/>, data/characters.db, git-ignored). Items are stored by BaseItemTypes
/// HASH32 and rebuilt through the <see cref="ItemCatalog"/>, so the save holds no client-side layout. Every change is a
/// transaction: it reads the row, changes one part and writes it back, and nothing else writes in between.
/// </summary>
public static class CharacterSaves
{
    public sealed record SavedSocket(SocketColour Colour, SavedItem? Gem = null);

    /// <summary>A mod by its Mods.dat Id (hashes are the client's lookup key, Ids are what people read), the list it is
    /// in and its stat values.</summary>
    public sealed record SavedMod(string Id, ModSection Section, List<int> Values);

    /// <summary>Mods: null in saves from before mods (the item gets its type's implicits again), else every mod.
    /// A missing defence roll keeps the old minimum (zero); raw 32 preserves the native special state. Saves from before
    /// influences, split and synthesised read as none of them.</summary>
    public sealed record SavedItem(uint Type, byte ItemLevel = 1, byte Quality = 0, int Charges = 0, ushort StackSize = 1,
        List<SavedSocket>? Sockets = null, List<byte>? Links = null, int GemExperience = 0,
        ItemRarity Rarity = ItemRarity.Normal, bool Identified = true, List<SavedMod>? Mods = null, List<uint>? Name = null,
        int GemVariant = 0, bool Corrupted = false, byte Fractured = 0, bool Mirrored = false, byte GemFlags = 0, ushort? Visual = null,
        byte DefenceBaseRoll = 0, ItemInfluence Influences = ItemInfluence.None, bool Split = false, bool Synthesised = false,
        bool Foreseeing = false, uint ForeseeSeed = 0, byte? AlternateQualityType = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SavedItem? OriginalItem = null,
        bool Vestigial = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HeistBlueprintState? HeistBlueprint = null)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SavedItem? SkinTransferSource { get; init; }

        // Keep the public constructor/deconstructor ABI for already installed mods.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public byte MemoryStrands { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public byte Intangibility { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? RequiredLevel { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public byte? RelicStyle { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ushort? ScryingAreaHash { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ChartData? Chart { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public RitualEncounterData? RitualEncounter { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IncursionTempleData? IncursionTemple { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public UltimatumTrialData? UltimatumTrial { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ExpeditionSagaData? ExpeditionSaga { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public uint? BrequelFruitLevel { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Foulborn { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public MercenaryContractData? MercenaryContract { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool MercenaryLocked { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CustomName { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? SkillBarGemId { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, string>? ContentData { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public MapKeyData? MapKey { get; init; }
        /// <summary>A skill gem's imbued support (<see cref="Item.SupportGemIndex"/>), 0 for none.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public ushort SupportGemIndex { get; init; }
    }

    public sealed record SavedPlacement(uint Id, byte X, byte Y, SavedItem Item);

    /// <summary>A Monster Statue decoration: the MonsterVarieties HASH16 and the actor variation (5 the stone pose).</summary>
    public sealed record SavedMonsterStatue(int X, int Y, float Rotation, ushort MonsterHash16, ushort Scale = 100, byte Variation = 5);

    /// <summary>A worn cosmetic: the record picked (a MtxTypes row + 1), the 0x1f9 option byte it was picked with and the
    /// record's MtxTypes HASH32, which names it in every game version. A save without the hash was written by a 3.29.3b
    /// build: its record is a 3.29.3b row (<see cref="CosmeticMigration"/>).</summary>
    public sealed record SavedCosmetic(uint Record, byte Option = 0, uint? Hash = null);

    /// <summary>Skill bar: slot index → a GrantedEffects Id, "Gem/&lt;gem id&gt;/&lt;effect id&gt;" for a specific gem,
    /// "Action/&lt;ActionTypes Id&gt;" for a basic action ("Action/Move") or "" for a cleared slot. Experience: the
    /// character's total (its level is the account's; a save from another level is ignored). Passives: the allocated
    /// nodes' PassiveSkillGraphId. Waypoints: the WorldAreas Ids of the activated waypoints; Visited: of the areas
    /// entered (their visit quest flags reveal the World panel's pins). QuestFlags: the quest flags quests set
    /// (QuestFlags.dat Ids, 12-quests.md §5). Gold: only in older saves, see <see cref="TakeGold"/>. StartWeapon: the
    /// class's start weapon while it waits on the ground for the character to pick it up (<see cref="PlayerInventories.StartWeapon"/>).
    /// PortalCosmetic: the MicrotransactionPortalVariations row the character's portals use (null = the base effect), so a
    /// /cosmetic portal choice survives a relog. Cosmetics: what the Cosmetics tab (K) wears, MicrotransactionSlot Id →
    /// the picked record (<see cref="MtxCatalog"/>: a MtxTypes row + 1). SkillCosmetics: the Cosmetics tab's skill
    /// slots, <see cref="SkillCosmeticKey"/> (a gem's BaseItemTypes HASH32 and effect slot type) → the picked record
    /// (every gem of that type wears it). ClusterPassives: the cluster jewel nodes the client allocated (its expansion
    /// layout ids, not PassiveSkillGraphIds). QuestRefundsCredited: the quest flags whose QuestStaticRewards refund
    /// points the save has had (<see cref="CreditQuestRefunds(Save)"/>). PantheonMajor / PantheonMinor: the chosen
    /// Pantheon gods, by PantheonPanelLayout Id (<see cref="SetPantheon"/>). AttackInPlaceSlots / SkillBarMask52: the skill
    /// bar's per-slot bitmasks sent back with S→C 0x53 (<see cref="SetSkillBarOption"/>). KilledVarieties: the
    /// MonsterVarieties Ids whose death freed a room NPC (Quests.NpcRule.FreedBy), so the freed NPC stays freed after a
    /// relog (<see cref="AddKilledVarieties"/>).</summary>
    public sealed record Save(Dictionary<byte, List<SavedPlacement>> Inventories, Dictionary<int, string>? SkillBar = null,
        uint? Experience = null, List<ushort>? Passives = null, List<string>? Waypoints = null, List<string>? Visited = null,
        List<string>? QuestFlags = null, ushort? ExtraPassivePoints = null,
        Dictionary<ushort, ushort>? MasteryEffects = null, uint? Gold = null, ushort? RefundPoints = null,
        SavedItem? StartWeapon = null, ushort? PortalCosmetic = null, Dictionary<byte, SavedCosmetic>? Cosmetics = null,
        Dictionary<string, SavedCosmetic>? SkillCosmetics = null, List<string>? ActiveAuras = null, bool? PetrifiedBlood = null,
        string? SelectedHideout = null, OpeningTutorial? Tutorial = null, AscendancyProgress? MainAscendancy = null,
        byte? Descendancy = null, List<ushort>? DescendancyNodes = null,
        Dictionary<string, Dictionary<string, HideoutPlacement>>? HideoutPlacements = null,
        Dictionary<string, List<SavedMonsterStatue>>? MonsterStatues = null,
        uint? Life = null, uint? Mana = null, VitalsSession? VitalsOwner = null, List<ushort>? ClusterPassives = null,
        ushort? Sulphite = null, Dictionary<ushort, string>? Tattoos = null,
        Dictionary<ushort, ushort>? TattooKeystones = null, List<List<ushort>>? AtlasPassivePresets = null,
        ushort? AtlasPassivePoints = null, string? SelectedAtlasLayout = null, Dictionary<string, string>? ModuleData = null,
        List<string>? QuestRefundsCredited = null, string? PantheonMajor = null, string? PantheonMinor = null,
        ushort? AttackInPlaceSlots = null, ushort? SkillBarMask52 = null, string? Stance = null)
    {
        /// <summary>MonsterVarieties Ids whose death freed a room NPC (<see cref="AddKilledVarieties"/>).</summary>
        public List<string>? KilledVarieties { get; init; }
        /// <summary>Fields this build doesn't know (a newer build wrote them): kept as they are by the next write.</summary>
        [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    public static readonly JsonSerializerOptions Opts = new();

    /// <summary>Deferred class gems and progress for new characters. Null preserves older pre-granted starter kits.</summary>
    public sealed record OpeningTutorial(SavedItem SkillGem, SavedItem SupportGem,
        bool Talked = false, bool ZombieKilled = false, bool ChestOpened = false, bool SkillClaimed = false, bool SupportClaimed = false,
        string? Id = null, bool WeaponPromptHeard = false, bool WakeUpShown = false);
    public static (bool ZombieKilled, bool ChestOpened)? TutorialWallProgress(string character) =>
        Look(character)?.Tutorial is { } tutorial ? (tutorial.ZombieKilled, tutorial.ChestOpened) : null;

    public static void ChangeTutorial(string character, Func<OpeningTutorial, OpeningTutorial> change) =>
        Update(character, s => s.Tutorial is { } tutorial ? s with { Tutorial = change(tutorial) } : s);
    public static void SetTutorial(string character, OpeningTutorial tutorial) => Update(character, s => s with { Tutorial = tutorial });

    /// <summary>The character's save, or null when it has none, with the experience gained since it was last saved
    /// (<see cref="AddExperience"/>): every write that loads it saves that too. A save that can't be read throws
    /// <see cref="UnreadableSaveException"/> and stays as it is.</summary>
    public static Save? Load(string character)
    {
        var save = Saves.LoadCharacter(character);
        return save is not null && UnsavedExperience.TryGetValue(character, out uint xp) ? save with { Experience = xp } : save;
    }

    public static void Write(string character, Save save) => Saves.PutCharacter(character, save);

    // The saves as last read, for the readers below that only look at a part: a fight asks for the skill cosmetics, the
    // remembered auras and a module's text many times a second, and reading the whole save from its tables each time (its
    // items and their mods with it) held the send gate and the instance's lock for seconds in a crowd (2026-11-13: 1766
    // reads in ten seconds for 1000 kills). A save is kept only while SaveDatabase.Unchanged says nothing can have changed,
    // so the first read after any write, this server's or another process's, is from the tables again. It is never handed
    // out whole: its lists and dictionaries are the kept copy's own, and Load still gives every caller a save of its own.
    sealed class SeenSaves
    {
        public (long Own, long Others) At;
        public readonly Dictionary<string, Save?> ByName = new(StringComparer.Ordinal);
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SaveDatabase, SeenSaves> Seen = [];

    static Save? Look(string character)
    {
        if (Saves.TryGetCachedCharacter(character, out var cached)) return cached;
        var db = Saves.Db;
        return db.Read(() =>
        {
            if (db.Unchanged is not { } at) return Saves.LoadCharacter(character);
            var seen = Seen.GetOrCreateValue(db);
            if (seen.At != at) { seen.ByName.Clear(); seen.At = at; }
            if (!seen.ByName.TryGetValue(character, out var save)) seen.ByName[character] = save = Saves.LoadCharacter(character);
            return save;
        });
    }

    public static void SetHideoutPlacement(string character, string area, string key, HideoutPlacement placement) =>
        Update(character, save =>
        {
            var areas = save.HideoutPlacements is null
                ? new Dictionary<string, Dictionary<string, HideoutPlacement>>() : new(save.HideoutPlacements);
            var positions = areas.TryGetValue(area, out var prior)
                ? new Dictionary<string, HideoutPlacement>(prior) : [];
            positions[key] = placement;
            areas[area] = positions;
            return save with { HideoutPlacements = areas };
        });

    /// <summary>The Monster Statue decorations saved for one hideout area.</summary>
    public static IReadOnlyList<SavedMonsterStatue> MonsterStatues(string character, string area) =>
        Load(character)?.MonsterStatues?.GetValueOrDefault(area) ?? [];

    public static void AddMonsterStatue(string character, string area, SavedMonsterStatue statue) =>
        Update(character, save =>
        {
            var areas = save.MonsterStatues is null
                ? new Dictionary<string, List<SavedMonsterStatue>>() : new(save.MonsterStatues);
            var list = areas.TryGetValue(area, out var prior) ? new List<SavedMonsterStatue>(prior) : [];
            list.Add(statue);
            areas[area] = list;
            return save with { MonsterStatues = areas };
        });

    public static void SetSelectedHideout(string character, string area) => Update(character, s => s with { SelectedHideout = area });

    /// <summary>The character's Pantheon gods, by PantheonPanelLayout Id (TheBrineKing, Tukohama …; null = none), so they
    /// survive changes to the table's order (campaign/pantheon.md §4).</summary>
    public static void SetPantheon(string character, string? major, string? minor) =>
        Update(character, s => s with { PantheonMajor = major, PantheonMinor = minor });


    /// <summary>A module's saved text (IPlayerWorld.CharacterData). A save from before Delve was a module has its sulphite here.</summary>
    public static string? ModuleData(string character, string key) => Look(character) is not { } save ? null
        : save.ModuleData?.GetValueOrDefault(key) ?? (key == "delve.sulphite" ? save.Sulphite?.ToString() : null);

    /// <summary>Changes a module's saved text atomically; a null result changes nothing.</summary>
    public static bool ChangeModuleData(string character, string key, Func<string?, string?> change) => Saves.Atomically(() =>
    {
        var current = Load(character);
        string? existing = current is null ? null
            : current.ModuleData?.GetValueOrDefault(key) ?? (key == "delve.sulphite" ? current.Sulphite?.ToString() : null);
        if (change(existing) is not { } next) return false;
        var save = current ?? new Save([]);
        Write(character, save with { ModuleData = new(save.ModuleData ?? []) { [key] = next } });
        return true;
    });

    /// <summary>Removes a module's saved key atomically; true when the key existed and was removed.</summary>
    public static bool RemoveModuleData(string character, string key) => Saves.Atomically(() =>
    {
        var current = Look(character);
        if (current?.ModuleData is null || !current.ModuleData.ContainsKey(key)) return false;
        Update(character, s =>
        {
            if (s.ModuleData is null || !s.ModuleData.ContainsKey(key)) return s;
            var next = new Dictionary<string, string>(s.ModuleData);
            next.Remove(key);
            return s with { ModuleData = next };
        });
        return true;
    });

    /// <summary>Lists saved module data keys for <paramref name="character"/> (optionally filtered by ordinal <paramref name="prefix"/>).</summary>
    public static IReadOnlyList<string> ModuleDataKeys(string character, string? prefix = null)
    {
        if (Look(character)?.ModuleData is not { Count: > 0 } data) return [];
        IEnumerable<string> keys = data.Keys;
        if (!string.IsNullOrEmpty(prefix))
            keys = keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal));
        return [.. keys.OrderBy(k => k, StringComparer.Ordinal)];
    }

    /// <summary>A saved-vitals writer. Retired transfer owners retain their token so only that exact failed
    /// transfer can resume; a newer area's token can never be reclaimed by the old connection.</summary>
    public sealed record VitalsSession(Guid CharacterId, Guid SessionId, bool Retired = false);

    public static (uint Life, uint Mana) BeginVitalsSession(string character, Guid characterId, Guid sessionId,
        string? league, Func<Save?, (uint Life, uint Mana)> initialize) => Saves.Atomically(() =>
    {
        if (!VitalsCharacterMatches(character, characterId, league))
            throw new InvalidOperationException("The resource owner is no longer the admitted character");
        var save = Load(character);
        // A reused name must not inherit a prior identity's pools, even if an older server retained that save.
        var initial = initialize(save?.VitalsOwner is { } owner && owner.CharacterId != characterId ? null : save);
        Write(character, (save ?? new Save([])) with
        {
            Life = initial.Life, Mana = initial.Mana, VitalsOwner = new(characterId, sessionId),
        });
        return initial;
    });

    /// <summary>Only the currently admitted UUID/session may save pools, including its ordinary logout save.</summary>
    public static bool SaveVitals(string character, Guid characterId, Guid sessionId, string? league,
        uint life, uint mana, bool retire = false) =>
        SaveVitals(character, characterId, sessionId, league, life, mana, retire, allowRetired: false);

    public static bool SaveVitals(string character, Guid characterId, Guid sessionId, string? league,
        uint life, uint mana, bool retire, bool allowRetired) =>
        ChangeVitalsSession(character, characterId, sessionId, league, life, mana, wasRetired: false, retired: retire, allowRetired: allowRetired);

    public static bool ResumeVitalsSession(string character, Guid characterId, Guid sessionId, string? league,
        uint life, uint mana) => ChangeVitalsSession(character, characterId, sessionId, league,
            life, mana, wasRetired: true, retired: false);

    static bool ChangeVitalsSession(string character, Guid characterId, Guid sessionId, string? league,
        uint life, uint mana, bool wasRetired, bool retired, bool allowRetired = false) => Saves.Atomically(() =>
    {
        if (!VitalsCharacterMatches(character, characterId, league) || Load(character) is not { } save) return false;
        bool matchedActive = save.VitalsOwner == new VitalsSession(characterId, sessionId, wasRetired);
        bool matchedRetired = allowRetired && !wasRetired && save.VitalsOwner == new VitalsSession(characterId, sessionId, true);
        if (!matchedActive && !matchedRetired) return false;
        Write(character, save with { Life = life, Mana = mana, VitalsOwner = new(characterId, sessionId, matchedRetired || retired) });
        return true;
    });

    static bool VitalsCharacterMatches(string character, Guid characterId, string? league) =>
        new SqliteAccountStore(Saves.Db).FindCharacter(character) is { } current
        && HardcoreDeathRules.TicketMatches(current, characterId, league);

    public const string CraftedAspectsModuleDataKey = "Game.CraftedAspects";
    public const string CooldownTriggersModuleDataKey = "Game.CooldownTriggers";
    public const int WeaponSet2SlotOffset = 100;
    const string SkillBarAttackInPlaceSet2Key = "Game.SkillBar.AttackInPlace.Set2";
    const string SkillBarMask52Set2Key = "Game.SkillBar.Mask52.Set2";

    public static void ClearActiveAuras(string character) => Update(character, save =>
    {
        if (save.ModuleData is null
            || (!save.ModuleData.ContainsKey(CraftedAspectsModuleDataKey)
                && !save.ModuleData.ContainsKey(CooldownTriggersModuleDataKey)))
            return save with { ActiveAuras = [] };
        var data = new Dictionary<string, string>(save.ModuleData, StringComparer.Ordinal);
        data.Remove(CraftedAspectsModuleDataKey);
        data.Remove(CooldownTriggersModuleDataKey);
        return save with { ActiveAuras = [], ModuleData = data.Count == 0 ? null : data };
    });
    public static void SetStance(string character, string stance) => Update(character, save => save with { Stance = stance });

    static List<string> ReadModuleDataList(Save? save, string key) =>
        save?.ModuleData is { } data && data.TryGetValue(key, out string? raw) && !string.IsNullOrEmpty(raw)
            ? [.. raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
            : [];

    static Save WriteModuleDataKey(Save save, string key, string? value)
    {
        var data = save.ModuleData is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(save.ModuleData, StringComparer.Ordinal);
        if (string.IsNullOrEmpty(value)) data.Remove(key);
        else data[key] = value;
        return save with { ModuleData = data.Count == 0 ? null : data };
    }

    public static IReadOnlyList<string> RememberedCraftedAspects(string character) =>
        ReadModuleDataList(Look(character), CraftedAspectsModuleDataKey);

    public static void SetCraftedAspectActive(string character, string effectId, bool active)
    {
        if (!active && !RememberedCraftedAspects(character).Any(e => string.Equals(e, effectId, StringComparison.OrdinalIgnoreCase)))
            return;
        Update(character, save =>
        {
            var list = ReadModuleDataList(save, CraftedAspectsModuleDataKey);
            list.RemoveAll(e => string.Equals(e, effectId, StringComparison.OrdinalIgnoreCase));
            if (active && !string.IsNullOrWhiteSpace(effectId)) list.Add(effectId);
            return WriteModuleDataKey(save, CraftedAspectsModuleDataKey, list.Count == 0 ? null : string.Join(',', list));
        });
    }

    public static IReadOnlyList<string> RememberedCooldownTriggers(string character) =>
        ReadModuleDataList(Look(character), CooldownTriggersModuleDataKey);

    public static void SetCooldownTriggerActive(string character, string key, bool active)
    {
        if (!active && !RememberedCooldownTriggers(character).Any(e => string.Equals(e, key, StringComparison.OrdinalIgnoreCase)))
            return;
        Update(character, save =>
        {
            var list = ReadModuleDataList(save, CooldownTriggersModuleDataKey);
            list.RemoveAll(e => string.Equals(e, key, StringComparison.OrdinalIgnoreCase));
            if (active && !string.IsNullOrWhiteSpace(key)) list.Add(key);
            return WriteModuleDataKey(save, CooldownTriggersModuleDataKey, list.Count == 0 ? null : string.Join(',', list));
        });
    }

    /// <summary>Persist aura intent by stable GrantedEffects Id, replacing any alias of the same aura family.</summary>
    public static void SetAuraActive(string character, string effect, bool active)
    {
        if (StanceCatalog.IsSource(effect))
        {
            Update(character, save =>
            {
                string family = StanceCatalog.SourceFamily(effect);
                var auras = (save.ActiveAuras ?? []).Where(id => StanceCatalog.SourceFamily(id) != family).ToList();
                string selected = family == StanceCatalog.BloodAndSand
                    ? StanceCatalog.PersistedSelection(effect, save.Stance)
                    : StanceCatalog.Selection(save.Stance ?? StanceCatalog.BloodSelection);
                if (active) auras.Add(StanceCatalog.RuntimeEffectId(effect, selected));
                return save with { ActiveAuras = auras };
            });
            return;
        }
        Update(character, save =>
        {
            string family = AuraCatalog.Family(effect);
            var auras = (save.ActiveAuras ?? []).Where(id => AuraCatalog.Family(id) != family).ToList();
            if (active) auras.Add(effect);
            return save with { ActiveAuras = auras };
        });
    }

    /// <summary>The selected stance is one canonical choice; Blood is implicit when no state is saved.</summary>
    public static void SetActiveStance(string character, string? selected) => Update(character, save => save with
    {
        Stance = selected,
    });

    /// <summary>Whether Petrified Blood should be running after entering an area (its own intent; it is not an
    /// aura).</summary>
    public static void SetPetrifiedBlood(string character, bool active) =>
        Update(character, save => save with { PetrifiedBlood = active });

    /// <summary>What the character's save remembers to restore outside a town: the auras that were on (GrantedEffects
    /// Ids), the stance and whether Petrified Blood was on.</summary>
    public static (IReadOnlyList<string> Auras, string? Stance, bool PetrifiedBlood) Remembered(string character) =>
        Look(character) is { } save ? (save.ActiveAuras ?? (IReadOnlyList<string>)[], save.Stance, save.PetrifiedBlood == true) : ([], null, false);

    public static int SkillBarSlotKey(int slot, byte weaponSet) =>
        weaponSet == 1 ? slot + WeaponSet2SlotOffset : slot;

    public static Dictionary<int, string> SkillBarForSet(Save? save, byte weaponSet)
    {
        var result = new Dictionary<int, string>();
        if (save?.SkillBar is not { Count: > 0 } bar) return result;
        foreach (var (k, v) in bar)
        {
            if (weaponSet == 1)
            {
                if (k >= WeaponSet2SlotOffset) result[k - WeaponSet2SlotOffset] = v;
            }
            else
            {
                if (k is >= 0 and < WeaponSet2SlotOffset) result[k] = v;
            }
        }
        return result;
    }

    public static (ushort? AttackInPlace, ushort? Mask52) SkillBarOptions(Save? save, byte weaponSet)
    {
        if (weaponSet != 1) return (save?.AttackInPlaceSlots, save?.SkillBarMask52);
        ushort? aip = save?.ModuleData is { } d1 && d1.TryGetValue(SkillBarAttackInPlaceSet2Key, out string? s1) && ushort.TryParse(s1, out ushort v1) ? v1 : null;
        ushort? m52 = save?.ModuleData is { } d2 && d2.TryGetValue(SkillBarMask52Set2Key, out string? s2) && ushort.TryParse(s2, out ushort v2) ? v2 : null;
        return (aip, m52);
    }

    /// <summary>Records what a skill bar slot holds (see <see cref="Save.SkillBar"/>), keeping the saved items.</summary>
    public static void SetSkillBar(string character, byte slot, string entry) =>
        SetSkillBar(character, slot, entry, weaponSet: 0);

    public static void SetSkillBar(string character, byte slot, string entry, byte weaponSet) => Update(character, save =>
    {
        var bar = save.SkillBar is null ? new Dictionary<int, string>() : new Dictionary<int, string>(save.SkillBar);
        bar[SkillBarSlotKey(slot, weaponSet)] = entry;
        return save with { SkillBar = bar };
    });

    public static void UpdateSkillBar(string character, IReadOnlyList<int> removed, IReadOnlyList<(int Slot, string Entry)> added) =>
        UpdateSkillBar(character, removed, added, weaponSet: 0);

    public static void UpdateSkillBar(string character, IReadOnlyList<int> removed, IReadOnlyList<(int Slot, string Entry)> added, byte weaponSet) =>
        Update(character, save =>
        {
            var bar = save.SkillBar is null ? new Dictionary<int, string>() : new Dictionary<int, string>(save.SkillBar);
            foreach (int slot in removed) bar.Remove(SkillBarSlotKey(slot, weaponSet));
            foreach (var (slot, entry) in added) bar[SkillBarSlotKey(slot, weaponSet)] = entry;
            return save with { SkillBar = bar };
        });

    public static void SetSkillBarOption(string character, bool attackInPlace, byte slot, bool on) =>
        SetSkillBarOption(character, attackInPlace, slot, on, null);

    /// <summary>Sets or clears a skill bar slot's bit in one of the two option masks (C→S 0x4f "Always Attack Without
    /// Moving", or 0x52). <paramref name="seed"/> is the mask the character counts as having had until now, for a save
    /// that holds none: the first box the player touches then keeps the other slots' own defaults instead of clearing
    /// them. What those defaults are belongs to the caller (Game.AttackInPlaceDefaults).</summary>
    public static void SetSkillBarOption(string character, bool attackInPlace, byte slot, bool on, ushort? seed) => Update(character, save =>
    {
        byte activeSet = save.ModuleData is { } md && md.TryGetValue("inventory.weaponSet", out string? ws) && ws == "1" ? (byte)1 : (byte)0;
        return ApplySkillBarOption(save, attackInPlace, slot, on, seed, activeSet);
    });

    public static void SetSkillBarOption(string character, bool attackInPlace, byte slot, bool on, ushort? seed, byte weaponSet) =>
        Update(character, save => ApplySkillBarOption(save, attackInPlace, slot, on, seed, weaponSet));

    static Save ApplySkillBarOption(Save save, bool attackInPlace, byte slot, bool on, ushort? seed, byte weaponSet)
    {
        if (weaponSet == 1)
        {
            var (curAip, curM52) = SkillBarOptions(save, 1);
            ushort mask = (attackInPlace ? curAip : curM52) ?? seed ?? 0;
            mask = on ? (ushort)(mask | 1 << slot) : (ushort)(mask & ~(1 << slot));
            return WriteModuleDataKey(save, attackInPlace ? SkillBarAttackInPlaceSet2Key : SkillBarMask52Set2Key, mask.ToString());
        }
        ushort set1Mask = (attackInPlace ? save.AttackInPlaceSlots : save.SkillBarMask52) ?? seed ?? 0;
        set1Mask = on ? (ushort)(set1Mask | 1 << slot) : (ushort)(set1Mask & ~(1 << slot));
        return attackInPlace ? save with { AttackInPlaceSlots = set1Mask } : save with { SkillBarMask52 = set1Mask };
    }

    /// <summary>Records the character's inventories and its start weapon still on the ground, keeping the rest of the save.</summary>
    public static void SetInventories(string character, Dictionary<byte, List<SavedPlacement>> inventories, SavedItem? startWeapon = null) =>
        Saves.Atomically(() =>
        {
            uint? unsavedXp = UnsavedExperience.TryGetValue(character, out uint xp) ? xp : null;
            if (!Saves.PutCharacterInventories(character, inventories, startWeapon, unsavedXp))
                Write(character, new Save(inventories, Experience: unsavedXp, StartWeapon: startWeapon));
        });

    /// <summary>The character's level: from its saved experience. The account's level (Auth, the ticket's) is only a copy
    /// for the character list, which a failed update at a level-up leaves behind; it counts only for a save without
    /// experience (an older one, or none).</summary>
    public static int LevelOf(Save? save, int accountLevel, IReadOnlyList<uint>? levelStarts = null) => save?.Experience is uint xp
        ? Progression.LevelFor(xp, levelStarts ?? CharacterStats.LevelStarts)
        : Math.Clamp(accountLevel, 1, Progression.MaxLevel);

    /// <summary>Records the character's experience (a level set by hand) at once, keeping the rest of the save.</summary>
    public static void SetExperience(string character, uint experience)
    {
        // Through the unsaved total, so a kill's gain meanwhile adds to this one instead of to the old total.
        UnsavedExperience[character] = experience;
        try { SaveExperience(character); }
        catch
        {
            UnsavedExperience.TryRemove(new KeyValuePair<string, uint>(character, experience));   // not set: the caller hears why
            throw;
        }
    }

    /// <summary>Records the portal cosmetic (/cosmetic portal): a MicrotransactionPortalVariations row, 0 for the base
    /// effect, which is stored as no field so an older save keeps reading as the default.</summary>
    public static void SetPortalCosmetic(string character, ushort variation) =>
        Update(character, s => s with { PortalCosmetic = variation == 0 ? null : variation });

    /// <summary>Records what a Cosmetics tab slot wears (null empties it), keeping the rest of the save.</summary>
    public static void SetCosmetic(string character, byte slot, SavedCosmetic? worn) => Update(character, s =>
    {
        var cosmetics = s.Cosmetics is null ? new Dictionary<byte, SavedCosmetic>() : new Dictionary<byte, SavedCosmetic>(s.Cosmetics);
        if (worn is null) cosmetics.Remove(slot); else cosmetics[slot] = worn;
        return s with { Cosmetics = cosmetics.Count == 0 ? null : cosmetics };
    });

    /// <summary>A skill cosmetic's save key: the gem's BaseItemTypes HASH32 (hex) / its effect slot type
    /// (MicrotransactionSkillGemEffectSlotTypes row).</summary>
    public static string SkillCosmeticKey(uint gem, byte slotType) => $"{gem:x8}/{slotType}";

    /// <summary>The gem HASH32 of a <see cref="SkillCosmeticKey"/>, or null for a key it did not write.</summary>
    public static uint? SkillCosmeticGem(string key) =>
        key.Split('/') is [var gem, _] && uint.TryParse(gem, System.Globalization.NumberStyles.HexNumber, null, out uint g) ? g : null;

    /// <summary>Records what a gem type's skill slot wears (null empties it), keeping the rest of the save.</summary>
    public static void SetSkillCosmetic(string character, uint gem, byte slotType, SavedCosmetic? worn) => Update(character, s =>
    {
        var skills = s.SkillCosmetics is null ? new Dictionary<string, SavedCosmetic>() : new Dictionary<string, SavedCosmetic>(s.SkillCosmetics);
        if (worn is null) skills.Remove(SkillCosmeticKey(gem, slotType)); else skills[SkillCosmeticKey(gem, slotType)] = worn;
        return s with { SkillCosmetics = skills.Count == 0 ? null : skills };
    });

    /// <summary>The character's skill cosmetics by <see cref="SkillCosmeticKey"/>; empty when none are saved.</summary>
    public static IReadOnlyDictionary<string, SavedCosmetic> SkillCosmetics(string character) =>
        Look(character)?.SkillCosmetics ?? new Dictionary<string, SavedCosmetic>();

    /// <summary>The character's worn cosmetics by MicrotransactionSlot Id; empty when none are saved.</summary>
    public static IReadOnlyDictionary<byte, SavedCosmetic> Cosmetics(string character) =>
        Look(character)?.Cosmetics ?? new Dictionary<byte, SavedCosmetic>();

    /// <summary>The character's portal cosmetic, 0 (the base effect) when none is saved.</summary>
    public static ushort PortalCosmetic(string character) => Look(character)?.PortalCosmetic ?? 0;

    /// <summary>How long experience may wait in memory before it is saved (<see cref="SaveExperience()"/>).</summary>
    public static readonly TimeSpan ExperienceSaveInterval = TimeSpan.FromSeconds(5);

    // The character's experience total gained since it was last saved. Kills come by the hundred per second, and a
    // committed write per kill would queue the Gateway behind the disk; a crash or a power cut loses at most the last few
    // seconds of it. Shared by every connection of the character, so an older connection's gains still count.
    static readonly ConcurrentDictionary<string, uint> UnsavedExperience = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Adds experience to the character's total (<paramref name="add"/>: the total before → after) and returns both. The
    /// total is the character's, not a connection's copy: gains from an older connection still running (an area change) or
    /// from several tasks at once all count. It is kept in memory and saved within <see cref="ExperienceSaveInterval"/>,
    /// at a level-up, when the connection ends, or with any other write of the character's save. A save without
    /// experience starts from <paramref name="start"/>.
    /// </summary>
    public static (uint Before, uint After) AddExperience(string character, uint start, Func<uint, uint> add)
    {
        uint before = 0, after = 0;
        // The last run of either function is the one stored (ConcurrentDictionary retries a lost race).
        UnsavedExperience.AddOrUpdate(character,
            name => after = add(before = Saves.CharacterExperience(name).Experience ?? start),
            (_, total) => after = add(before = total));
        return (before, after);
    }

    /// <summary>
    /// The character's experience as <see cref="Load"/> gives it (the unsaved total, else the saved one; null when it has no
    /// save), without reading the whole save: every kill asks, and a whole save is its items and their mods too
    /// (2026-11-16: about 0.8 ms and 300 KB a read for a 55-item save).
    /// </summary>
    public static uint? Experience(string character)
    {
        // The unsaved total first: it is dropped only after a save holding it is written, so when it is missing the row is
        // current. (Reading the row first could miss both when a save is written between the two reads.)
        bool unsaved = UnsavedExperience.TryGetValue(character, out uint xp);
        var (saved, experience) = Saves.CharacterExperience(character);
        return !saved ? null : unsaved ? xp : experience;
    }

    /// <summary>Saves the character's unsaved experience, if any. A character with no save any more (deleted) only drops it.</summary>
    public static void SaveExperience(string character)
    {
        if (!UnsavedExperience.ContainsKey(character)) return;
        uint? flushed = null;
        Saves.Atomically(() =>
        {
            // Sample inside the write transaction: a queued flush must not restore XP captured before a level reset.
            if (!UnsavedExperience.TryGetValue(character, out uint xp)) return;
            Saves.PutCharacterExperience(character, xp);
            flushed = xp;
        });
        if (flushed is { } saved)
            UnsavedExperience.TryRemove(new KeyValuePair<string, uint>(character, saved)); // a later gain waits for the next save
    }

    /// <summary>Saves every character's unsaved experience (the Gateway's timer, its shutdown). One that can't be saved
    /// stays in memory for the next try and doesn't stop the others.</summary>
    public static void SaveExperience()
    {
        foreach (string character in UnsavedExperience.Keys)
            try { SaveExperience(character); }
            catch (IOException e) { Console.WriteLine($"[saves] experience of {character} not saved yet: {e.Message}"); }
    }

    /// <summary>Drops a character's unsaved experience without saving it: its save is gone (deleted), and a new character
    /// of that name must not get it.</summary>
    public static void ForgetExperience(string character) => UnsavedExperience.TryRemove(character, out _);

    /// <summary>Read-only character directory entry from <c>account_characters</c> combined with saved experience and
    /// ascendancy (for directory/age/ladder queries).</summary>
    public sealed record CharacterSummary(string Name, CharacterClass Class, int Level, uint Experience, string League,
        string AreaId, DateTimeOffset CreatedUtc, bool HardcoreDead, string? Ascendancy, string? AscendancyFamily = null);

    static DateTimeOffset ParseUtc(string text)
    {
        try
        {
            return DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind);
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            throw new UnreadableSaveException(Saves.Db.Path, $"character timestamp in {Saves.Db.Path} can't be read ({e.Message})", e);
        }
    }

    static CharacterSummary ReadSummary(Microsoft.Data.Sqlite.SqliteDataReader r)
    {
        string name = r.GetString(0);
        uint xp = UnsavedExperience.TryGetValue(name, out uint unsaved) ? unsaved : (uint)Math.Max(0L, r.GetInt64(3));
        return new(name, (CharacterClass)r.GetInt64(1), checked((int)r.GetInt64(2)), xp, r.GetString(4), r.GetString(5),
            ParseUtc(r.GetString(6)), r.GetInt64(7) != 0, r.IsDBNull(8) ? null : r.GetString(8),
            r.IsDBNull(9) ? null : r.GetString(9));
    }

    public static CharacterSummary? LookupCharacter(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !Saves.IsOpen) return null;
        return Saves.Db.Read(() =>
        {
            using var c = Saves.Db.Command(
                "SELECT ac.name, ac.class, ac.level, coalesce(cs.experience, 0), ac.league, ac.area_id, " +
                "ac.created_utc, ac.hardcore_death_utc IS NOT NULL, ca.ascendancy, ca.family " +
                "FROM account_characters ac " +
                "LEFT JOIN character_saves cs ON cs.name = ac.name AND cs.deleted_utc IS NULL " +
                "LEFT JOIN character_ascendancies ca ON ca.save = cs.id " +
                "WHERE ac.name = $v LIMIT 1",
                ("$v", name.Trim()));
            using var r = c.ExecuteReader();
            return r.Read() ? ReadSummary(r) : null;
        });
    }

    /// <summary>Read-only character entry for an account's characters in a league, respecting league/SSF/HC-death isolation.</summary>
    public sealed record LeagueCharacterInfo(Guid Id, string Name, CharacterClass Class, int Level, uint Experience,
        string League, string AreaId, string? LastTown, DateTimeOffset CreatedUtc, DateTimeOffset LastPlayedUtc,
        bool HardcoreDead, bool PermanentlyDead, string? Ascendancy, string? AscendancyFamily = null);

    /// <summary>Looks up the owning account name for <paramref name="character"/> from <c>account_characters</c>, or null if unknown.</summary>
    public static string? AccountOf(string character)
    {
        if (string.IsNullOrWhiteSpace(character) || !Saves.IsOpen) return null;
        return Saves.Db.Read(() =>
        {
            using var c = Saves.Db.Command(
                "SELECT a.name FROM accounts a JOIN account_characters ac ON ac.account_id = a.id WHERE ac.name = $v LIMIT 1",
                ("$v", character.Trim()));
            using var r = c.ExecuteReader();
            return r.Read() ? r.GetString(0) : null;
        });
    }

    /// <summary>Lists an account's characters in <paramref name="league"/> (exact league/SSF isolation). Dead or voided
    /// Hardcore characters are excluded unless <paramref name="includeDead"/> is true.</summary>
    public static IReadOnlyList<LeagueCharacterInfo> GetLeagueCharacters(string account, string league, bool includeDead = false)
    {
        if (string.IsNullOrWhiteSpace(account) || string.IsNullOrWhiteSpace(league) || !Saves.IsOpen) return [];
        var store = new SqliteAccountStore(Saves.Db);
        if (store.FindAccount(account.Trim()) is not { } acc) return [];
        string targetLeague = league.Trim();
        return Saves.Db.Read(() =>
        {
            using var c = Saves.Db.Command(
                "SELECT ac.id, ac.name, ac.class, ac.level, coalesce(cs.experience, 0), ac.league, ac.area_id, ac.last_town, " +
                "ac.created_utc, ac.last_played_utc, ac.hardcore_death_utc IS NOT NULL, coalesce(ac.hardcore_death_permanent, 0), " +
                "ca.ascendancy, ca.family " +
                "FROM account_characters ac " +
                "LEFT JOIN character_saves cs ON cs.name = ac.name AND cs.deleted_utc IS NULL " +
                "LEFT JOIN character_ascendancies ca ON ca.save = cs.id " +
                "WHERE ac.account_id = $account AND ac.league = $league COLLATE NOCASE " +
                "ORDER BY ac.created_utc ASC, ac.id ASC",
                ("$account", acc.Id.ToString()), ("$league", targetLeague));
            using var r = c.ExecuteReader();
            var list = new List<LeagueCharacterInfo>();
            while (r.Read())
            {
                string name = r.GetString(1);
                string charLeague = r.GetString(5);
                bool hcDead = r.GetInt64(10) != 0;
                bool permDead = r.GetInt64(11) != 0;
                bool isVoid = string.Equals(charLeague, HardcoreDeathRules.VoidLeague, StringComparison.OrdinalIgnoreCase);
                if (!includeDead && (permDead || isVoid)) continue;
                bool hasCached = Saves.TryGetCachedCharacter(name, out var cachedSave) && cachedSave is not null;
                uint xp = UnsavedExperience.TryGetValue(name, out uint unsaved) ? unsaved
                    : hasCached && cachedSave!.Experience is uint cachedXp ? cachedXp
                    : (uint)Math.Max(0L, r.GetInt64(4));
                int accountLevel = checked((int)r.GetInt64(3));
                int level = xp > 0 ? Math.Max(accountLevel, Progression.LevelFor(xp, CharacterStats.LevelStarts)) : accountLevel;
                string? ascendancy = hasCached && cachedSave!.MainAscendancy?.Selection is { } sel ? sel.Id
                    : r.IsDBNull(12) ? null : r.GetString(12);
                string? ascendancyFamily = hasCached && cachedSave!.MainAscendancy?.Selection is { } selFam ? selFam.Family.Name()
                    : r.IsDBNull(13) ? null : r.GetString(13);
                list.Add(new LeagueCharacterInfo(
                    Guid.Parse(r.GetString(0)),
                    name,
                    (CharacterClass)r.GetInt64(2),
                    level,
                    xp,
                    charLeague,
                    r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetString(7),
                    ParseUtc(r.GetString(8)),
                    ParseUtc(r.GetString(9)),
                    hcDead,
                    permDead,
                    ascendancy,
                    ascendancyFamily));
            }
            return list;
        });
    }

    public static IReadOnlyList<CharacterSummary> TopLeagueCharacters(string league, int limit = 10)
    {
        if (string.IsNullOrWhiteSpace(league) || limit <= 0 || !Saves.IsOpen) return [];
        return Saves.Db.Read(() =>
        {
            using var c = Saves.Db.Command(
                "SELECT ac.name, ac.class, ac.level, coalesce(cs.experience, 0), ac.league, ac.area_id, " +
                "ac.created_utc, ac.hardcore_death_league IS NOT NULL AND ac.hardcore_death_league = $league COLLATE NOCASE, " +
                "ca.ascendancy, ca.family " +
                "FROM account_characters ac " +
                "LEFT JOIN character_saves cs ON cs.name = ac.name AND cs.deleted_utc IS NULL " +
                "LEFT JOIN character_ascendancies ca ON ca.save = cs.id " +
                "WHERE ac.league = $league COLLATE NOCASE OR ac.hardcore_death_league = $league COLLATE NOCASE " +
                "ORDER BY ac.level DESC, coalesce(cs.experience, 0) DESC, ac.name COLLATE NOCASE ASC " +
                "LIMIT $limit",
                ("$league", league), ("$limit", limit));
            using var r = c.ExecuteReader();
            var list = new List<CharacterSummary>();
            while (r.Read()) list.Add(ReadSummary(r));
            return list;
        });
    }

    /// <summary>Sets (or clears) quest flags (QuestFlags.dat Ids) in the save and keeps the others, so flags another
    /// connection set meanwhile stay. Session flags (SessionQuestFlags.dat, e.g. a1q6-FairgravesAggro) are never saved. A
    /// flag set for the first time with QuestStaticRewards refund points (a1q8-UsedRewardBook: 2) credits them in the same
    /// write, once (<see cref="Save.QuestRefundsCredited"/>): refund points are spent, so they cannot be derived from the
    /// flags as the passive points are.</summary>
    public static void ChangeQuestFlags(string character, IEnumerable<string> flags, bool on) => Update(character, s =>
    {
        var states = QuestStates.Default;
        var changed = flags.Where(f => !states.IsSession(f)).ToList();
        var saved = new HashSet<string>(s.QuestFlags ?? []);
        if (on) saved.UnionWith(changed); else saved.ExceptWith(changed);
        s = s with { QuestFlags = [.. saved.Order()] };
        return on ? CreditQuestRefunds(s) : s;
    });

    /// <summary>The save with the refund points of its quest flags that it has not been credited yet (QuestStaticRewards).</summary>
    public static Save CreditQuestRefunds(Save s)
    {
        var (points, flags) = QuestStaticRewards.Default.NewRefunds(s.QuestFlags ?? [], s.QuestRefundsCredited ?? []);
        if (flags.Count == 0) return s;
        return s with
        {
            RefundPoints = (ushort)Math.Min(ushort.MaxValue, (s.RefundPoints ?? 0) + points),
            QuestRefundsCredited = [.. (s.QuestRefundsCredited ?? []).Union(flags).Order()],
        };
    }

    /// <summary>Credits the refund points of quest flags the save has but was not credited for (a save from before the
    /// credit, a flag set by hand in the database); the refund points afterwards.</summary>
    public static ushort CreditQuestRefunds(string character)
    {
        Update(character, CreditQuestRefunds);
        return Load(character)?.RefundPoints ?? 0;
    }

    /// <summary>Records the allocated passives (PassiveSkillGraphId) with their mastery effects (node → effect HASH16), and
    /// the refund points when given, in one write.</summary>
    public static void SetPassives(string character, IEnumerable<ushort> nodes, IReadOnlyDictionary<ushort, ushort> effects, ushort? refundPoints = null) =>
        Update(character, s => s with { Passives = [.. nodes], MasteryEffects = new(effects), RefundPoints = refundPoints ?? s.RefundPoints });

    /// <summary>Records the cluster jewel nodes the client allocated, in the order it sent them.</summary>
    public static void SetClusterPassives(string character, IEnumerable<ushort> nodes) =>
        Update(character, s => s with { ClusterPassives = [.. nodes] });

    /// <summary>Records the Atlas layout selected on the map device, by AtlasNode Id.</summary>
    public static void SetAtlasLayout(string character, string layout) =>
        Update(character, s => s with { SelectedAtlasLayout = layout });

    /// <summary>The Atlas layout the character selected (an AtlasNode Id), or null before it picked one (382).</summary>
    public static string? AtlasLayout(string character) => Look(character)?.SelectedAtlasLayout;

    /// <summary>Records the three Atlas passive presets (PassiveSkillGraphId lists) and the points the character has.</summary>
    public static void SetAtlasPassives(string character, IReadOnlyList<IReadOnlyList<ushort>> presets, ushort points) =>
        Update(character, s => s with
        {
            AtlasPassivePresets = [.. presets.Select(p => p.ToList())],
            AtlasPassivePoints = points,
        });

    /// <summary>Records the applied tattoos (passive node -> tattoo name). The map is independent of the allocated
    /// passive list: unallocating a tattooed passive does not remove the tattoo.</summary>
    public static void SetTattoos(string character, IReadOnlyDictionary<ushort, string> tattoos,
        IReadOnlyDictionary<ushort, ushort>? keystones = null) =>
        Update(character, s => s with
        {
            Tattoos = new(tattoos),
            TattooKeystones = keystones is null ? s.TattooKeystones : new(keystones),
        });

    /// <summary>The Descendancy.dat row the client draws as its second ascendancy layer (Affliction's Wildwood
    /// specialisations, the 3.29 Bloodline classes); 0 clears it. The nodes belong to that row's tree. The expected row
    /// and nodes are the connection's copy: a newer selection or allocation makes this write fail like the main
    /// ascendancy's snapshot, instead of replacing it.</summary>
    public const string UnlockedDescendanciesModuleKey = "descendancy.unlocked";

    /// <summary>Returns all unlocked Descendancy.dat rows saved on <paramref name="save"/> (from
    /// <see cref="UnlockedDescendanciesModuleKey"/> in <see cref="Save.ModuleData"/> and <see cref="Save.Descendancy"/>).</summary>
    public static List<byte> UnlockedDescendanciesOf(Save? save)
    {
        var set = new HashSet<byte>();
        if (save?.ModuleData?.TryGetValue(UnlockedDescendanciesModuleKey, out string? raw) == true
            && !string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                if (JsonSerializer.Deserialize<List<byte>>(raw, Opts) is { } list)
                    foreach (byte b in list)
                        if (b != 0) set.Add(b);
            }
            catch (JsonException) { }
        }
        if (save?.Descendancy is { } active && active != 0) set.Add(active);
        return [.. set.Order()];
    }

    static Dictionary<string, string>? WithUnlockedDescendancy(Save s, byte row)
    {
        if (row == 0) return s.ModuleData;
        var set = new HashSet<byte>(UnlockedDescendanciesOf(s)) { row };
        string json = JsonSerializer.Serialize<List<byte>>([.. set.Order()], Opts);
        if (s.ModuleData?.TryGetValue(UnlockedDescendanciesModuleKey, out string? existing) == true && existing == json)
            return s.ModuleData;
        return new Dictionary<string, string>(s.ModuleData ?? []) { [UnlockedDescendanciesModuleKey] = json };
    }

    public static void SetDescendancy(string character, byte row, IEnumerable<ushort>? nodes = null,
        byte? expectedRow = null, IReadOnlySet<ushort>? expectedNodes = null) =>
        Update(character, s =>
        {
            if (expectedRow is { } expected && (s.Descendancy ?? 0) != expected) throw new PassiveProgressConflictException();
            if (expectedNodes is not null && !expectedNodes.SetEquals(s.DescendancyNodes ?? [])) throw new PassiveProgressConflictException();
            return s with
            {
                Descendancy = row,
                DescendancyNodes = [.. nodes ?? []],
                ModuleData = WithUnlockedDescendancy(s, row),
            };
        });

    /// <summary>Records <paramref name="row"/> as an unlocked Descendancy.dat row on <paramref name="character"/> without
    /// changing the currently active row or its allocated nodes.</summary>
    public static void UnlockDescendancy(string character, byte row)
    {
        if (row == 0) return;
        Saves.Atomically(() =>
        {
            var save = Load(character) ?? new Save([]);
            var next = WithUnlockedDescendancy(save, row);
            if (!ReferenceEquals(next, save.ModuleData))
                Write(character, save with { ModuleData = next });
        });
    }

    /// <summary>
    /// Main ascendancy identity, its own nodes/point awards and any associated ordinary-node/refund changes commit in
    /// one transaction. Callers validate first and publish runtime state only after the outermost transaction commits.
    /// Unrelated saved fields (including fields from newer builds) are retained.
    /// </summary>
    public static void SetMainAscendancy(string character, AscendancyProgress progress, IEnumerable<ushort>? passives = null,
        IReadOnlyDictionary<ushort, ushort>? effects = null, ushort? refundPoints = null, PassiveProgressSnapshot? expected = null) => Update(character, s =>
    {
        if (expected is not null && !expected.Matches(s)) throw new PassiveProgressConflictException();
        return s with
        {
            MainAscendancy = progress with { Nodes = progress.Allocated.ToArray(), Awards = progress.EarnedAwards.ToArray() },
            Passives = passives is null ? s.Passives : [.. passives],
            MasteryEffects = effects is null ? s.MasteryEffects : new(effects),
            RefundPoints = refundPoints ?? s.RefundPoints,
        };
    });

    /// <summary>
    /// The passive state a connection based its mutation on. Captured copies are compared inside the write transaction,
    /// so an old area cannot replace a newer area's choices, allocations or refund payment. Unrelated fields are merged.
    /// </summary>
    public sealed class PassiveProgressSnapshot
    {
        readonly string _ascendancy;
        readonly ushort[] _passives;
        readonly Dictionary<ushort, ushort> _masteries;
        readonly ushort _refundPoints;

        public PassiveProgressSnapshot(AscendancyProgress? ascendancy, IEnumerable<ushort>? passives,
            IReadOnlyDictionary<ushort, ushort>? masteries, ushort refundPoints)
        {
            _ascendancy = AscendancyJson(ascendancy);
            _passives = passives?.ToArray() ?? [];
            _masteries = masteries is null ? [] : new(masteries);
            _refundPoints = refundPoints;
        }

        public static PassiveProgressSnapshot From(Save? save) =>
            new(save?.MainAscendancy, save?.Passives, save?.MasteryEffects, save?.RefundPoints ?? 0);

        public bool Matches(Save save) => _refundPoints == (save.RefundPoints ?? 0) &&
            _passives.SequenceEqual(save.Passives ?? []) &&
            _masteries.Count == (save.MasteryEffects?.Count ?? 0) &&
            _masteries.All(kv => save.MasteryEffects is not null && save.MasteryEffects.TryGetValue(kv.Key, out ushort value) && value == kv.Value) &&
            _ascendancy == AscendancyJson(save.MainAscendancy);

        static string AscendancyJson(AscendancyProgress? progress)
        {
            progress ??= new();
            return JsonSerializer.Serialize(progress with { Nodes = progress.Allocated.ToArray(), Awards = progress.EarnedAwards.ToArray() }, Opts);
        }
    }

    /// <summary>
    /// Changes a selection/point award from the latest durable state, not an old area's connection copy. In particular,
    /// simultaneous completion/retry of two Labyrinth tiers cannot overwrite one another's awards. The returned state
    /// may be published after the outermost transaction commits; a failed write returns nothing.
    /// </summary>
    public static AscendancyProgress ChangeMainAscendancy(string character, Func<AscendancyProgress, AscendancyProgress> change) =>
        Saves.Atomically(() =>
        {
            var save = Load(character) ?? new Save([]);
            var progress = change(save.MainAscendancy ?? new());
            progress = progress with { Nodes = progress.Allocated.ToArray(), Awards = progress.EarnedAwards.ToArray() };
            Write(character, save with { MainAscendancy = progress });
            return progress;
        });

    /// <summary>Records the extra passive skill points from /add_passive_points.</summary>
    public static void SetExtraPassivePoints(string character, ushort points) =>
        Update(character, s => s with { ExtraPassivePoints = points });

    /// <summary>Records the refund points (0x33's first u16; /add_refund_points grants them for now).</summary>
    public static void SetRefundPoints(string character, ushort points) =>
        Update(character, s => s with { RefundPoints = points });


    /// <summary>Takes the gold an older save kept with the character (gold is the account's now, AccountStash.Gold): the
    /// amount, 0 when there is none; the save no longer holds it.</summary>
    public static uint TakeGold(string character) => Saves.Atomically(() =>
    {
        if (Load(character) is not { Gold: uint gold } save) return 0u;
        Write(character, save with { Gold = null });
        return gold;
    });

    /// <summary>Records the character's activated waypoints, keeping the rest of the save.</summary>
    public static void SetWaypoints(string character, IEnumerable<string> areaIds) => Update(character, s => s with { Waypoints = [.. areaIds] });

    /// <summary>Records the areas the character has entered, keeping the rest of the save.</summary>
    public static void SetVisited(string character, IEnumerable<string> areaIds) => Update(character, s => s with { Visited = [.. areaIds] });

    /// <summary>Adds activated waypoints to the saved ones (another connection's additions meanwhile stay).</summary>
    public static void AddWaypoints(string character, IEnumerable<string> areaIds) =>
        Update(character, s => s with { Waypoints = [.. (s.Waypoints ?? []).Union(areaIds)] });

    /// <summary>Adds entered areas to the saved ones (another connection's additions meanwhile stay).</summary>
    public static void AddVisited(string character, IEnumerable<string> areaIds) =>
        Update(character, s => s with { Visited = [.. (s.Visited ?? []).Union(areaIds)] });

    /// <summary>Adds the monster varieties whose death freed a room NPC (Quests.NpcRule.FreedBy) to the saved ones, so
    /// the freed NPC stays freed after a relog.</summary>
    public static void AddKilledVarieties(string character, IEnumerable<string> varietyIds) =>
        Update(character, s => s with { KilledVarieties = [.. (s.KilledVarieties ?? []).Union(varietyIds)] });

    static void Update(string character, Func<Save, Save> change) =>
        Saves.Atomically(() => Write(character, change(Load(character) ?? new Save([]))));

    // An unavailable socket stays empty on the wire, but retains the original save payload until its mod returns.
    static ItemSocket RestoreSocket(SavedSocket saved, ItemCatalog catalog)
    {
        if (saved.Gem is not { } gem) return new(saved.Colour);
        if (catalog.ByHash(gem.Type) is not null) return new(saved.Colour, FromSaved(gem, catalog));
        Console.WriteLine($"[saves] keeping unavailable socketed item 0x{gem.Type:x8} until its content returns");
        return new(saved.Colour) { UnavailableGem = gem };
    }

    internal const string SavedGemMarker = "LocalExile/SkillGem";
    internal static bool UnavailableGem(SavedItem item, ItemCatalog catalog) =>
        item.ContentData?.ContainsKey(SavedGemMarker) == true && catalog.ByHash(item.Type) is null;

    internal static SavedPlacement PendingGem(SavedPlacement placement) => placement with
    {
        Item = placement.Item with { ContentData = new Dictionary<string, string>(placement.Item.ContentData ?? [], StringComparer.Ordinal) { [SavedGemMarker] = "pending" } }
    };

    static Dictionary<string, string>? SaveContent(Item item)
    {
        var data = item.ContentData is { Count: > 0 } content ? new Dictionary<string, string>(content, StringComparer.Ordinal) : null;
        if (item.Components.Contains("SkillGem")) (data ??= [])[SavedGemMarker] = "1";
        return data;
    }

    static Dictionary<string, string>? RestoreContent(SavedItem saved)
    {
        if (saved.ContentData is not { Count: > 0 } data) return null;
        var result = new Dictionary<string, string>(data, StringComparer.Ordinal);
        result.Remove(SavedGemMarker);
        return result.Count == 0 ? null : result;
    }

    // The art is saved for uniques and for corrupted items: a Vaal Orb or Djinn-touched brick keeps the unique's art on
    // the rare it makes. Everything else loads its base type's art.
    public static SavedItem ToSaved(Item i, ModCatalog? mods = null) => new(i.TypeHash, i.ItemLevel, i.Quality, i.Charges, i.StackSize,
        i.Sockets.Count == 0 ? null : [.. i.Sockets.Select(s =>
            new SavedSocket(s.Colour, s.Gem is not null ? ToSaved(s.Gem, mods) : (SavedItem?)s.UnavailableGem))],
        i.Links is null ? null : [.. i.Links], i.GemExperience, i.Rarity, i.Identified,
        [.. i.Mods.Select(m => new SavedMod(mods?.ByHash(m.Hash)?.Id ?? $"0x{m.Hash:x4}", m.Section, [.. m.Values]))],
        i.NameWords.Count == 0 ? null : [.. i.NameWords], i.GemVariant, i.Corrupted, i.FracturedCount, i.Mirrored, i.GemFlags, i.Rarity == ItemRarity.Unique || i.Corrupted ? i.VisualIdentity : null,
        i.DefenceBaseRoll, i.Influences, i.Split, i.Synthesised, i.Foreseeing, i.ForeseeSeed, i.AlternateQualityType,
        i.OriginalItem is null ? null : ToSaved(i.OriginalItem, mods), i.Vestigial, i.HeistBlueprint)
        { SkinTransferSource = i.SkinTransferSource is null ? null : ToSaved(i.SkinTransferSource, mods), MemoryStrands = i.MemoryStrands, Intangibility = i.Intangibility, RequiredLevel = i.RequiredLevel,
            RelicStyle = i.RelicStyle, ScryingAreaHash = i.ScryingAreaHash, Chart = i.Chart, RitualEncounter = i.RitualEncounter, UltimatumTrial = i.UltimatumTrial,
            IncursionTemple = i.IncursionTemple, ExpeditionSaga = i.ExpeditionSaga,
            BrequelFruitLevel = i.BrequelFruitLevel, Foulborn = i.Foulborn,
            MercenaryContract = i.MercenaryContract, MercenaryLocked = i.MercenaryLocked,
            Note = i.Note, CustomName = i.CustomName, SkillBarGemId = i.SkillBarGemId,
            ContentData = SaveContent(i), MapKey = i.MapKey,
            SupportGemIndex = i.SupportGemIndex };

    /// <summary>The item again, with its socketed gems and mods. Unknown socket contents stay attached to the saved host. An unknown host type or mod throws
    /// <see cref="UnknownSavedItemException"/>: dropping it would lose it at the next save.</summary>
    public static Item FromSaved(SavedItem s, ItemCatalog catalog)
    {
        if (catalog.ByHash(s.Type) is not { } t)
            throw new UnknownSavedItemException($"item type 0x{s.Type:x8}" + (catalog.Error is { } e ? $" ({e})" : ""));
        bool emptyResonator = ItemCatalog.ResonatorSockets(t) > 0 && (s.Sockets ?? []).All(k => k.Gem is null);
        if (emptyResonator) t = catalog.EmptyResonatorType(t);
        ItemCatalog.BaseType? fragmentUpgrade = !s.Corrupted && !s.Mirrored && s.Mods is not { Count: > 0 } && s.Sockets is not { Count: > 0 }
            ? catalog.NormalizedFragment(t) : null;
        if (fragmentUpgrade is not null) t = fragmentUpgrade;
        // An Energy Blade saved without its original item (main's /item or Kingsmarch rewards could make one) loads as an
        // ordinary sword of its class, keeping everything else: dropping it would lose it, and sent as is it crashes the client.
        var standIn = s.OriginalItem is null ? catalog.TransformedStandIn(t) : null;
        var orphanBlade = standIn is null ? null : t;
        if (standIn is not null)
        {
            Console.WriteLine($"[saves] {t.Name} 0x{t.Hash:x8} without its original item loads as {standIn.Name} 0x{standIn.Hash:x8}");
            t = standIn;
        }
        var created = ItemCatalog.CreateWithoutContract(t, defenceBaseRoll: s.DefenceBaseRoll);
        if (s.HeistBlueprint is not { Wings.Count: > 0 } && t.Components.Contains("HeistBlueprint"))
            created = GameEvents.CompleteNewItem(t, created, Random.Shared);
        var item = created with
        {
            VisualIdentity = (fragmentUpgrade is not null || standIn is not null ? null : s.Visual) ?? t.VisualIdentity,
            DefenceBaseRoll = s.DefenceBaseRoll,
            ItemLevel = s.ItemLevel, Quality = s.Quality, Charges = s.Charges,
            StackSize = fragmentUpgrade is not null ? Math.Clamp(s.StackSize, (ushort)1, Math.Max((ushort)1, t.MaxStack)) : s.StackSize,
            GemExperience = s.GemExperience, GemVariant = s.GemVariant, GemFlags = s.GemFlags,
            Sockets = emptyResonator ? ItemCatalog.ResonatorSocketList(t)
                : [.. (s.Sockets ?? []).Select(k => RestoreSocket(k, catalog))],
            Links = emptyResonator ? null : s.Links, Rarity = s.Rarity, Identified = s.Identified, NameWords = s.Name ?? [], Corrupted = s.Corrupted, FracturedCount = s.Fractured, Mirrored = s.Mirrored,
            OriginalItem = s.OriginalItem is null ? null : FromSaved(s.OriginalItem, catalog),
            SkinTransferSource = s.SkinTransferSource is not { } source ? null : source.SkinTransferSource is null
                ? FromSaved(source, catalog) : throw new InvalidDataException("Nested skin transfers are not supported"),
            Influences = s.Influences, Split = s.Split, Synthesised = s.Synthesised, Vestigial = s.Vestigial, Foulborn = s.Foulborn,
            // A Blueprint saved without wings (made before every new one got them) keeps the fresh roll: the client
            // asserts "Heist: No wings" on the empty one.
            HeistBlueprint = s.HeistBlueprint is { Wings.Count: > 0 } ? s.HeistBlueprint : created.HeistBlueprint ?? s.HeistBlueprint, Chart = s.Chart, RitualEncounter = s.RitualEncounter, UltimatumTrial = s.UltimatumTrial,
            IncursionTemple = s.IncursionTemple, ExpeditionSaga = s.ExpeditionSaga, BrequelFruitLevel = s.BrequelFruitLevel,
            MercenaryContract = s.MercenaryContract, MercenaryLocked = s.MercenaryLocked,
            Foreseeing = s.Foreseeing, ForeseeSeed = s.ForeseeSeed, AlternateQualityType = s.AlternateQualityType,
            MemoryStrands = s.MemoryStrands, Intangibility = s.Intangibility,
            RelicStyle = s.RelicStyle, ScryingAreaHash = s.ScryingAreaHash, Note = s.Note, CustomName = s.CustomName, SkillBarGemId = s.SkillBarGemId,
            ContentData = RestoreContent(s),
            MapKey = s.MapKey, SupportGemIndex = s.SupportGemIndex,
        };
        if (s.Mods is not null)
        {
            var mods = s.Mods.Select(m => FromSaved(m, catalog.Mods)).ToList();
            // The blade's own implicit goes with the blade; replace it with the stand-in's implicit only when a blade
            // implicit was removed or no implicit remains (avoiding double-implicits on corrupted Vaal-implicit blades).
            if (orphanBlade is not null)
            {
                var kept = mods.Where(m => m.Section != ModSection.Implicit || !(orphanBlade.Implicits ?? []).Any(b => b.Hash == m.Hash)).ToList();
                if (kept.Count != mods.Count || !kept.Any(m => m.Section == ModSection.Implicit))
                    mods = [.. item.Mods.Where(m => m.Section == ModSection.Implicit), .. kept];
                else
                    mods = kept;
            }
            item = item with { Mods = mods };
        }
        // Repair the missing base socket on old ordinary items only if the saved implicit still grants it.
        if (t.HasOneSocket && item.Rarity != ItemRarity.Unique && item.Sockets.Count == 0)
        {
            var local = ItemModStats.Local(item, catalog.Mods);
            if (local.GetValueOrDefault(Stat.LocalHasXSockets) == 1 && !local.ContainsKey(Stat.LocalHasNoSockets))
                item = item with { Sockets = [new(SocketColour.White)], Links = [1] };
        }
        item = item with { RequiredLevel = s.RequiredLevel };
        // Older Stygian Vises could be saved with missing or ordinary sockets. Preserve every occupied layout.
        if (t.Id == AbyssJewels.StygianVise && item.Sockets.All(socket => !socket.HasAnyGem)
            && !item.Sockets.Any(socket => socket.Colour == SocketColour.Abyss))
        {
            var local = ItemModStats.Local(item, catalog.Mods);
            if (local.GetValueOrDefault(Stat.LocalHasXAbyssSockets) > 0 && !local.ContainsKey(Stat.LocalHasNoSockets))
                item = AbyssJewels.StygianSockets(item, local);
        }
        else if (item.Rarity == ItemRarity.Unique && item.Sockets.Count == 0 && t.Components.Contains("Sockets"))
        {
            var local = ItemModStats.Local(item, catalog.Mods);
            if (local.GetValueOrDefault(Stat.LocalHasXAbyssSockets) > 0 && !local.ContainsKey(Stat.LocalHasNoSockets))
                item = AbyssJewels.EquipmentSockets(item, t, catalog, local, new Random(item.TypeHash.GetHashCode()));
        }
        item = ImpossibleEscapeCatalogue.Migrate(item, catalog.Mods);
        return RadiusJewelCatalogue.Migrate(item, catalog.Mods);
    }

    /// <summary>The mod again, by Id, or by an "0x…" hash when Mods.dat was not loaded at save time.</summary>
    static ItemMod FromSaved(SavedMod m, ModCatalog mods)
    {
        var mod = m.Id.StartsWith("0x") && ushort.TryParse(m.Id[2..], System.Globalization.NumberStyles.HexNumber, null, out ushort h)
            ? mods.ByHash(h) : mods.ById(m.Id);
        return mod?.With(m.Section, m.Values, Random.Shared) ?? throw new UnknownSavedItemException($"mod {m.Id}");
    }
}

/// <summary>A save holds an item, gem or mod the extracted game data doesn't know (tables missing or out of date). The
/// login stops and the save stays as it is.</summary>
public sealed class UnknownSavedItemException(string what) : IOException(
    $"the save holds {what}, which the game data doesn't know; nothing was changed: extract the game data " +
    "(scripts/dev/extract-data.ps1, Agents/GettingStarted.md) and log in again");

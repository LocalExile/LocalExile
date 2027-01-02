using GameServer.Modding;

// What some GameEvents hand their subscribers (GameEvents.cs). `Player` is the player entity; `ModPlayer` is the same player as GameServer.Modding sees it.

/// <summary>A monster: its <c>MonsterVarieties.dat</c> id, name, level, rarity and where it is (cells).</summary>
public sealed record MonsterInfo(string VarietyId, string Name, int Level, GameServer.Core.Protocol.Instance.MonsterRarity Rarity, int X, int Y)
{
    /// <summary>Optional party snapshot taken before kill notifications or shared credit can be deferred.</summary>
    public IReadOnlyList<Player>? RecipientsAtDeath { get; init; }
    /// <summary>Retained world identity; zero for callers without a registered object.</summary>
    public uint ObjectId { get; init; }
    /// <summary>The monster whose summoning skill brought this one, when it is a summoned minion.</summary>
    public uint? SummonerId { get; init; }
}

/// <summary>A monster hit applied to a player (<see cref="GameEvents.MonsterHitTaken"/>): <paramref name="Incoming"/> per type
/// after conversion and before avoidance and mitigation, <paramref name="Taken"/> after mitigation and before absorption
/// or redirection, and <paramref name="Damage"/> the total life and energy shield lost to the hit.</summary>
public sealed record MonsterHitTaken(Player Player, uint AttackerId, SpawnedMonster Attacker, GameServer.Core.World.DamagePacket Incoming,
    GameServer.Core.World.DamagePacket Taken, int Damage, bool Blocked, double Now);

/// <summary>A hit a player took outside a monster's own hit (<see cref="GameEvents.SelfHitTaken"/>): reflected and
/// thorns damage, a released impale, or the player's own self-damage. <paramref name="Source"/> is the monster that
/// dealt it back, or null for the player's own. <paramref name="Incoming"/>, <paramref name="Taken"/> and
/// <paramref name="Damage"/> are as in <see cref="MonsterHitTaken"/>.</summary>
public sealed record SelfHitTaken(Player Player, SpawnedMonster? Source, GameServer.Core.World.DamagePacket Incoming,
    GameServer.Core.World.DamagePacket Taken, int Damage, bool Reflected, double Now);

/// <summary>A hit applied to a monster (<see cref="GameEvents.MonsterHitDealt"/>), after mitigation, avoidance, and
/// resource absorption. <paramref name="Damage"/> is the post-mitigation hit total (including critical and impale bonus,
/// before clamping to remaining life/energy shield); <paramref name="LifeLost"/> and <paramref name="ShieldLost"/> are
/// the actual resources removed. Per-type totals apportion <paramref name="Damage"/> when the hit supplies a typed
/// breakdown (otherwise only known shares such as <paramref name="Chaos"/> or physical impale bonus are populated).</summary>
public readonly record struct MonsterHitDealt(
    Player Player,
    uint TargetId,
    SpawnedMonster Target,
    int Damage,
    int LifeLost,
    int ShieldLost,
    int Physical,
    int Fire,
    int Cold,
    int Lightning,
    int Chaos,
    bool Critical,
    bool DirectPlayerHit,
    bool KillingBlow,
    bool Reflected,
    double Now);

/// <summary>A typed damage-over-time tick applied to a monster (<see cref="GameEvents.MonsterDamageOverTime"/>), after
/// mitigation and resource absorption. <paramref name="Damage"/> is the mitigated tick before clamping to remaining
/// life/energy shield; <paramref name="LifeLost"/> and <paramref name="ShieldLost"/> are the actual resources removed.</summary>
public readonly record struct MonsterDamageOverTime(
    Player Player,
    uint TargetId,
    SpawnedMonster Target,
    GameServer.Core.World.DamageType Type,
    int Damage,
    int LifeLost,
    int ShieldLost,
    bool KillingBlow,
    double Now);

/// <summary>A monster the player killed, after its kill was committed (<see cref="GameEvents.MonsterKilled"/>).</summary>
public sealed record MonsterKill(Player Player, MonsterInfo Monster)
{
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    /// <summary>When Gravebind credits a party member, the player whose kill/loot chain produced this death.</summary>
    public Player? Producer { get; init; }
}

/// <summary>An option picked in an NPC's dialogue (an <c>NPCTalk</c> row).</summary>
/// <param name="Player">Who picked it.</param>
/// <param name="Npc">The NPC's name.</param>
/// <param name="Category">The row's category: Gossip, Quests, QuestReward, BuyItems, SellItems …</param>
/// <param name="Option">Its text.</param>
/// <param name="Script">Its script.</param>
/// <param name="HasText">It has text and audio to play.</param>
/// <param name="Index">Its index among the NPC's options.</param>
/// <param name="Row">Its <c>NPCTalk</c> row.</param>
/// <param name="OpensGuildHideouts">A SelectHideout row's choice of list.</param>
/// <param name="RewardOffer">A QuestReward row's offer.</param>
public sealed record NpcOption(Player Player, string Npc, string Category, string Option, string Script, bool HasText, int Index, int Row,
    bool OpensGuildHideouts, int? RewardOffer)
{
    public IPlayer ModPlayer => Program.PlayerOf(Player);
}

/// <summary>A new instance's monsters are placed (<see cref="GameEvents.AreaPopulated"/>): the monsters' level, the
/// population's seed (for an encounter's own rolls) and the cells the packs and bosses took, to keep an encounter
/// apart from them.</summary>
public sealed record AreaPopulated(Player Player, byte Level, int Seed, IReadOnlyList<(int X, int Y)> Taken)
{
    public IPlayer ModPlayer => Program.PlayerOf(Player);
}

/// <summary>A gamble window as it opens (<see cref="GameEvents.Gambles"/>).</summary>
public sealed class GambleWindow
{
    public GambleWindow(Player player, string npc, int characterLevel) : this(player, npc, characterLevel, characterLevel) { }

    public GambleWindow(Player player, string npc, int characterLevel, int priceLevel)
    {
        Player = player;
        Npc = npc;
        CharacterLevel = characterLevel;
        PriceLevel = Math.Max(characterLevel, priceLevel);
    }

    public Player Player { get; }

    public IPlayer ModPlayer => Program.PlayerOf(Player);

    /// <summary>The NPC's <c>NPCs</c> id.</summary>
    public string Npc { get; }

    /// <summary>The character's level, which rolled item levels and offer unlock levels go by.</summary>
    public int CharacterLevel { get; }

    /// <summary>The level prices go by: at least <see cref="CharacterLevel"/>, raised to the account's league floor for a lower-level character.</summary>
    public int PriceLevel { get; }

    /// <summary>What the window offers, in order.</summary>
    public List<GambleOffer> Offers { get; } = [];
}

/// <summary>One offer of a gamble window: the item it shows (a <c>HiddenItem</c> row such as "Random Ring"), its price in gold,
/// what a purchase gives (null: nothing is bought) and the tab it is in.</summary>
public sealed record GambleOffer(ItemCatalog.BaseType Shown, uint Gold, Func<Random, GameServer.Core.Protocol.Instance.Item?> Roll, string Tab = "Gamble");

/// <summary>An item about to be placed into an inventory row (<see cref="GameEvents.InventoryPlacementRefusal"/>):
/// <paramref name="Replaced"/> is the single item that will be swapped onto the cursor, or null when none is displaced.</summary>
public sealed record InventoryPlacement(Player Player, byte Row, GameServer.Core.Protocol.Instance.Item Item,
    GameServer.Core.Protocol.Instance.InventoryItem? Replaced)
{
    /// <summary>Target cell X within the inventory row (0 for single-item rows or callers without grid coordinates).</summary>
    public byte X { get; init; }
    /// <summary>Target cell Y within the inventory row.</summary>
    public byte Y { get; init; }
    public IPlayer ModPlayer => Program.PlayerOf(Player);
}

/// <summary>An optional area encounter evaluating whether and at what level to spawn (<see cref="GameEvents.EncounterSpawn"/>).</summary>
public sealed class EncounterSpawnRequest(Player player, string kind, byte level, long chance, bool allowed)
{
    HashSet<byte>? _excludedAttributeMasks;

    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    /// <summary>Lowercase encounter kind identifier (e.g. <c>"mercenary"</c>).</summary>
    public string Kind { get; } = kind;
    /// <summary>Target area id being rolled (may differ from <c>Player.Layout.Id</c> during terrain planning before entry).</summary>
    public string AreaId { get; init; } = player.Layout.Id;
    /// <summary>Target area hash being rolled (may differ from <c>Player.Layout.Hash</c> during terrain planning before entry).</summary>
    public ushort AreaHash { get; init; } = player.Layout.Hash;
    /// <summary>Encounter level to spawn at (defaults to area level).</summary>
    public byte Level { get; set; } = level;
    /// <summary>Spawn chance percentage (0..100+).</summary>
    public long Chance { get; set; } = chance;
    /// <summary>Baseline area eligibility before mod overrides.</summary>
    public bool BaselineAllowed { get; } = allowed;
    /// <summary>Whether the current area is eligible to spawn this encounter.</summary>
    public bool Allowed { get; set; } = allowed;
    /// <summary>When true, guarantees spawning without a random roll (unless <see cref="Vetoed"/>).</summary>
    public bool Force { get; set; }
    /// <summary>Explicit refusal by a subscriber; takes precedence over <see cref="Allowed"/> and <see cref="Force"/>.</summary>
    public bool Vetoed { get; set; }
    /// <summary>Optional attribute masks excluded from selection (e.g. exiled mercenary attribute masks); null when none.</summary>
    public IReadOnlySet<byte>? ExcludedAttributeMasks => _excludedAttributeMasks;

    /// <summary>Excludes an attribute mask (e.g. Str=1, Dex=2, Int=4, StrDex=3, StrInt=5, DexInt=6, StrDexInt=0) from encounter selection.</summary>
    public void ExcludeAttributeMask(byte attributeMask) => (_excludedAttributeMasks ??= []).Add(attributeMask);
}

/// <summary>Stage of a mercenary encounter in an instance.</summary>
public enum MercenaryEncounterStage { None, Met, Talk, Countdown, Duel, Hired, Failed }

/// <summary>Duel offer kind chosen for a mercenary encounter.</summary>
public enum MercenaryEncounterOfferKind { None, TakeGearItem, TakeRucksack, Rematch, Hire, Custom }

/// <summary>Authoritative outcome of requesting a mercenary encounter duel action (<see cref="GameEvents.MercenaryEncounterAction"/>).</summary>
public enum MercenaryEncounterActionResult
{
    Accepted,
    NoEncounter,
    WrongStage,
    NotOwner,
    PlayerDead,
    InsufficientGold,
    RosterFull,
    Unavailable,
    Busy,
}

/// <summary>Snapshot of the active mercenary encounter in an instance (<see cref="GameEvents.MercenaryEncounterInspect"/>).</summary>
public sealed record MercenaryEncounterInfo(
    string AreaId,
    int ClassRow,
    int BuildRow,
    string AttributeId,
    byte AttributeMask,
    string BuildName,
    string DisplayName,
    byte Level,
    uint WagerCost,
    bool IsWarrantCall,
    bool IsInfamous,
    MercenaryEncounterStage Stage,
    string? OwnerName);

/// <summary>Request to start a mercenary encounter duel choice via <see cref="GameEvents.MercenaryEncounterAction"/>.</summary>
public sealed class MercenaryEncounterRequest(Player player, MercenaryEncounterOfferKind offerKind)
{
    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    public MercenaryEncounterOfferKind OfferKind { get; } = offerKind;
    /// <summary>Mod-defined identifier when <see cref="OfferKind"/> is <see cref="MercenaryEncounterOfferKind.Custom"/> (e.g. <c>"exile"</c>).</summary>
    public string? CustomOfferId { get; init; }
    /// <summary>For <see cref="MercenaryEncounterOfferKind.Hire"/>: join as active follower immediately (true) or send to reserve (false).</summary>
    public bool JoinImmediately { get; init; } = true;
    /// <summary>Whether to temporarily recruit on duel victory (for non-hire offers).</summary>
    public bool ShouldRecruit { get; init; }
    /// <summary>For <see cref="MercenaryEncounterOfferKind.TakeGearItem"/>: chosen encounter gear item ID.</summary>
    public uint ChosenItemId { get; init; }
    /// <summary>Optional voice event name played on winning a <see cref="MercenaryEncounterOfferKind.Custom"/> duel (defaults to <c>"Banish"</c>).</summary>
    public string? CustomWinVoiceEvent { get; init; }
}

/// <summary>Authoritative outcome of a resolved mercenary encounter duel (<see cref="GameEvents.MercenaryDuelResolved"/>).</summary>
public sealed record MercenaryDuelOutcome(
    Player Player,
    string AreaId,
    int ClassRow,
    int BuildRow,
    string AttributeId,
    byte AttributeMask,
    string BuildName,
    string DisplayName,
    byte Level,
    bool Won,
    MercenaryEncounterOfferKind OfferKind,
    string? CustomOfferId)
{
    public IPlayer ModPlayer => Program.PlayerOf(Player);
}

/// <summary>One exiled mercenary attribute entry (<c>0xa2</c> ruleset exiled pair): attribute mask and remaining encounter countdown.</summary>
public readonly record struct MercenaryExiledAttribute(byte AttributeMask, byte RemainingEncounters);

/// <summary>Evaluates companion follower eligibility and equipment rule overrides (<see cref="GameEvents.CompanionRules"/>).</summary>
public sealed class CompanionRuleCheck(Player player, bool canHavePermanentFollower)
{
    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    /// <summary>Whether the player may hire and bring a permanent companion follower.</summary>
    public bool CanHavePermanentFollower { get; set; } = canHavePermanentFollower;
    /// <summary>When true, permanent companions ignore per-slot unique item restrictions (retaining disabled-unique,
    /// level, armour tag, weapon class, and socket checks).</summary>
    public bool AllowAllUniqueSlots { get; set; }
}

/// <summary>Evaluates whether a companion may equip an item in an equipment slot (<see cref="GameEvents.CompanionEquip"/>).</summary>
public sealed class CompanionEquipCheck(Player player, byte equipmentRow, GameServer.Core.Protocol.Instance.Item item,
    int companionLevel, bool isPermanent)
{
    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    /// <summary>Equipment slot row (<see cref="PlayerInventories.BodyArmour"/>..<see cref="PlayerInventories.Belt"/>).</summary>
    public byte EquipmentRow { get; } = equipmentRow;
    public GameServer.Core.Protocol.Instance.Item Item { get; } = item;
    public int CompanionLevel { get; } = companionLevel;
    public bool IsPermanent { get; } = isPermanent;
    /// <summary>When true, waives per-slot unique item restrictions for this placement.</summary>
    public bool AllowUnique { get; set; }
    /// <summary>Optional refusal reason; non-null blocks equipping.</summary>
    public string? Refusal { get; set; }
}

/// <summary>Context passed to <see cref="GameEvents.CompanionStatSources"/> when evaluating a companion's live
/// stats.</summary>
public readonly record struct CompanionStatContext(
    Player Owner,
    uint EntityId,
    bool AffectedByFlasks,
    Func<ushort, bool>? HasExistingBuff = null);

/// <summary>Context passed to <see cref="GameEvents.CompanionBuffEffects"/> when syncing a companion's gear-driven
/// buffs.</summary>
public readonly record struct CompanionBuffSync(
    Player Owner,
    uint EntityId,
    IReadOnlyDictionary<uint, int> Stats,
    bool AffectedByFlasks = false,
    Func<ushort, bool>? HasExistingBuff = null);

/// <summary>What an area's first message carries for a module: terrain data, achievement sets.</summary>
public sealed record AreaHeader(byte[]? Terrain, IReadOnlyList<byte>? AchievementSets)
{
    public byte? Level { get; init; }
    public IReadOnlyList<IReadOnlyDictionary<uint, int>>? GroupedStats { get; init; }
}

/// <summary>A checked device recipe before payment: content may resolve an abstract destination or refuse it.</summary>
public sealed class MapOpening(Player player, IReadOnlyList<MapDevice.Slot> slots, bool campaign,
    MapDevice.Opening? opening, string reason)
{
    public Player Player { get; } = player;
    public IReadOnlyList<MapDevice.Slot> Slots { get; } = slots;
    public bool Campaign { get; } = campaign;
    public ushort Target { get; init; }
    /// <summary>Input indices used by the selected recipe; null retains the checked device's complete input.</summary>
    public IReadOnlyList<int>? ConsumeSlots { get; set; }
    public MapDevice.Opening? Opening { get; set; } = opening;
    public string Reason { get; set; } = reason;
    /// <summary>Whether a subscriber refused the opening with <see cref="Refuse"/>.</summary>
    public bool Refused { get; private set; }
    public bool ReturnToSource { get; set; }
    /// <summary>Run only after device activation succeeds and the final map is known.</summary>
    public List<Func<Player, MapDevice.OpenMap, Task>> OnActivated { get; } = [];
    /// <summary>Module-defined content keys handled by this opening's enabled providers.</summary>
    public HashSet<string> HandledContent { get; } = new(StringComparer.Ordinal);
    /// <summary>Content diagnostics, reported after every provider has checked the opening.</summary>
    public List<(string Content, string Message)> ContentWarnings { get; } = [];
    public IEnumerable<string> UnhandledContent => ContentWarnings
        .Where(w => !HandledContent.Contains(w.Content)).Select(w => w.Message);

    /// <summary>Refuses the opening for good: nothing is used, and no later subscriber is asked. Setting
    /// <see cref="Opening"/> to null instead lets a later one open something else with the same items.</summary>
    public void Refuse(string why)
    {
        Opening = null;
        Reason = why;
        Refused = true;
    }
}

/// <summary>A module's special reward pool added items for a player. Subscribers may add or change
/// <see cref="Rewards"/>; <see cref="PoolId"/> and <see cref="Details"/> identify the pool and its source context.</summary>
public sealed class RewardPoolRoll(
    Player player,
    string poolId,
    List<GameServer.Core.Protocol.Instance.Item> rewards,
    IReadOnlyDictionary<string, string>? details = null)
{
    static readonly IReadOnlyDictionary<string, string> NoDetails = new Dictionary<string, string>(StringComparer.Ordinal);

    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    public string PoolId { get; } = poolId;
    public IReadOnlyDictionary<string, string> Details { get; } = details ?? NoDetails;
    public List<GameServer.Core.Protocol.Instance.Item> Rewards { get; } = rewards;
}

/// <summary>A killed monster's drops, before they are rolled. The multipliers of several subscribers multiply.</summary>
public sealed class DropRoll(Player player, MonsterInfo monster)
{
    /// <summary>The same loot context used by regular drops from this kill.</summary>
    public DropContext? Context { get; init; }

    /// <summary>Roll item strands before selecting the final equipment base and explicit tiers.</summary>
    public Func<Random, byte>? RollStrands { get; set; }

    /// <summary>Who killed it.</summary>
    public Player Player { get; } = player;

    public IPlayer ModPlayer => Program.PlayerOf(Player);

    /// <summary>What died.</summary>
    public MonsterInfo Monster { get; } = monster;

    /// <summary>The defeated monster's affix count when supplied by the kill pipeline.</summary>
    public int? MonsterAffixCount { get; internal init; }

    /// <summary>Scales how many items drop (1: the server's own).</summary>
    public double Quantity { get; set; } = 1;

    /// <summary>Scales how often equipment drops magic or rare (1: the server's own).</summary>
    public double Rarity { get; set; } = 1;

    /// <summary>Scales the gold pile (1: the server's own).</summary>
    public double Gold { get; set; } = 1;

    /// <summary>Scales the chance of a map-related drop (a map; 1: the server's own), as the monster stat
    /// <c>map_related_item_drop_chance_+%_final_from_league</c> does.</summary>
    public double MapRelated { get; set; } = 1;

    /// <summary>Factors on what the server's own roll picks: the kinds (currency, gems, flasks, equipment), a map's base
    /// card and scarab chances, and single currency, card and scarab types (1: the server's own).</summary>
    public DropWeights Weights { get; } = new();

    /// <summary>True: nothing of the server's own drops (the <see cref="Items"/> still do).</summary>
    public bool Cancel { get; set; }

    /// <summary>Stackable items to drop as well, each a <c>BaseItemTypes</c> id or name and its count, split at the item's
    /// stack size (the <see cref="Items"/> still drop besides).</summary>
    public List<(string Item, int Count)> Stacks { get; } = [];

    /// <summary>Items to drop as well, each as /item takes it: a <c>BaseItemTypes</c> id or name, or a unique's name.</summary>
    public List<string> Items { get; } = [];

    HashSet<string>? _excludedBossRewards;

    /// <summary>Withhold a base type from the boss pool only. Other sources can still grant it on this kill.</summary>
    public void ExcludeBossReward(string baseTypeId) => (_excludedBossRewards ??= new(StringComparer.Ordinal)).Add(baseTypeId);
    public bool AllowsBossReward(string baseTypeId) => _excludedBossRewards?.Contains(baseTypeId) != true;

    /// <summary>Base types (a <c>BaseItemTypes</c> id or name) to drop as the kill's own items roll: its rarity chances
    /// (with <see cref="Rarity"/>) and the item level its rarity gives, so one may drop magic, rare or unique.</summary>
    public List<string> RolledItems { get; } = [];

    /// <summary>ItemClasses IDs to roll once each as bonus equipment of at least magic rarity. Repeated IDs are separate slots.</summary>
    public List<string> EquipmentSlots => _equipmentSlots ??= [];
    List<string>? _equipmentSlots;
    public IReadOnlyList<string> BonusEquipmentSlots => _equipmentSlots is { } slots ? slots : Array.Empty<string>();

    /// <summary>Items to drop as well, as they are: already made and rolled.</summary>
    public List<GameServer.Core.Protocol.Instance.Item> Made { get; } = [];

    /// <summary>Changes to every item the kill drops (the server's own, <see cref="Items"/> and <see cref="RolledItems"/>),
    /// in order: each takes a drop and returns what drops in its place (the drop itself, changed, or several of them).
    /// A change tells the drops it leaves alone by their type.</summary>
    public List<Func<ItemDrops.Drop, Random, IEnumerable<ItemDrops.Drop>>> Changes => _changes ??= [];
    List<Func<ItemDrops.Drop, Random, IEnumerable<ItemDrops.Drop>>>? _changes;

    /// <summary>The drops after every change.</summary>
    public IEnumerable<ItemDrops.Drop> Changed(IEnumerable<ItemDrops.Drop> drops, Random rng)
    {
        if (_changes is not null)
            foreach (var change in _changes) drops = drops.SelectMany(d => change(d, rng)).ToList();
        return drops;
    }

    Action? _onAward;

    /// <summary>Registers a reward to grant when gameplay commits this kill's loot.</summary>
    public void OnAward(Action reward) => _onAward += reward;

    /// <summary>Grants pending rewards once. Inspecting or transforming drops leaves them pending.</summary>
    public void Award()
    {
        if (_onAward is null) return;
        var awards = Interlocked.Exchange(ref _onAward, null);
        if (awards is null) return;
        foreach (var award in Delegate.EnumerateInvocationList(awards))
            GameEventOwners.Guard(nameof(DropRoll), nameof(Award), award);
    }

    // Keep the original multicast delegate until a roll mixes callback signatures.
    Delegate? _transforms;

    /// <summary>True when at least one post-roll transform was registered.</summary>
    public bool HasTransforms => _transforms is not null;

    /// <summary>Registers a post-roll callback that inspects or mutates the kill's rolled drops before they are
    /// stacked and placed on the ground. Multiple transforms run in registration order.</summary>
    public void AddTransform(Action<List<ItemDrops.Drop>> transform) => RegisterTransform(transform);

    /// <summary>Registers a transform with the current roll's random stream, including on loot previews.</summary>
    public void AddTransform(Action<List<ItemDrops.Drop>, Random> transform) => RegisterTransform(transform);

    void RegisterTransform(Delegate transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        _transforms = _transforms is null || _transforms.GetType() == transform.GetType()
            ? Delegate.Combine(_transforms, transform)
            : WithRandom(_transforms) + WithRandom(transform);
    }

    static Action<List<ItemDrops.Drop>, Random>? WithRandom(Delegate transform)
    {
        // Combining delegates needs the same runtime type, even for compatible parameter types.
        if (transform.GetType() == typeof(Action<List<ItemDrops.Drop>, Random>))
            return (Action<List<ItemDrops.Drop>, Random>)transform;
        // Adapt each subscriber separately so a throwing multicast handler cannot skip its siblings.
        Action<List<ItemDrops.Drop>, Random>? adapted = null;
        foreach (var callback in Delegate.EnumerateInvocationList(transform))
            if (callback is Action<List<ItemDrops.Drop>> legacy)
                adapted += (drops, _) => legacy(drops);
            else
                adapted += ((Action<List<ItemDrops.Drop>, Random>)callback).Invoke;
        return adapted;
    }

    /// <summary>For callers without a roll stream. RNG-aware transforms use <see cref="Random.Shared"/>.</summary>
    public void ApplyTransforms(List<ItemDrops.Drop> drops) => ApplyTransforms(drops, Random.Shared);

    /// <summary>Runs every registered post-roll transform on <paramref name="drops"/>, in registration order.
    /// A transform that throws is logged and skipped so later transforms and drop placement still run.</summary>
    public void ApplyTransforms(List<ItemDrops.Drop> drops, Random rng)
    {
        if (_transforms is Action<List<ItemDrops.Drop>> legacy)
            foreach (var transform in Delegate.EnumerateInvocationList(legacy))
                GameEventOwners.Guard(nameof(DropRoll), nameof(ApplyTransforms), () => transform(drops));
        else if (_transforms is Action<List<ItemDrops.Drop>, Random> aware)
            foreach (var transform in Delegate.EnumerateInvocationList(aware))
                GameEventOwners.Guard(nameof(DropRoll), nameof(ApplyTransforms), () => transform(drops, rng));
    }

    Action<List<ItemDrops.Drop>>? _placing;

    public bool HasPlacing => _placing is not null;

    /// <summary>Registers a callback on the kill's finished drops (after every server rule: corruption, identification,
    /// stacking), just before they are placed on the ground; it may take drops out of the list. Runs only for a kill
    /// whose loot is committed, never for an inspection.</summary>
    public void AddPlacing(Action<List<ItemDrops.Drop>> placing)
    {
        ArgumentNullException.ThrowIfNull(placing);
        _placing += placing;
    }

    /// <summary>Runs every <see cref="AddPlacing"/> callback on <paramref name="drops"/>, in order.</summary>
    public void ApplyPlacing(List<ItemDrops.Drop> drops)
    {
        if (_placing is null) return;
        foreach (var placing in Delegate.EnumerateInvocationList(_placing))
            GameEventOwners.Guard(nameof(DropRoll), nameof(ApplyPlacing), () => placing(drops));
    }
}

/// <summary>A kill's experience, before the character and its gems gain it.</summary>
public sealed class ExperienceGain(Player player, MonsterInfo monster, uint experience)
{
    /// <summary>Who gains it.</summary>
    public Player Player { get; } = player;

    public IPlayer ModPlayer => Program.PlayerOf(Player);

    /// <summary>What died.</summary>
    public MonsterInfo Monster { get; } = monster;

    /// <summary>The experience, after the server's level penalty; set it to change what is gained.</summary>
    public uint Experience { get; set; } = experience;
}

/// <summary>Stats added to the character, like /god's: the pools (life, mana) are not rebuilt from them. Values of the same stat add up.</summary>
public sealed class StatSheet(Player player)
{
    readonly Dictionary<uint, int> _added = new();

    /// <summary>Whose stats these are.</summary>
    public Player Player { get; } = player;

    public IPlayer ModPlayer => Program.PlayerOf(Player);

    /// <summary>Adds <paramref name="value"/> to the stat with this <c>Stats.dat</c> id (an unknown id is ignored).</summary>
    public void Add(uint stat, int value) =>
        _added[stat] = (int)Math.Clamp((long)_added.GetValueOrDefault(stat) + value, int.MinValue, int.MaxValue);

    /// <summary>What was added so far.</summary>
    public IReadOnlyDictionary<uint, int> Added => _added;
}

/// <summary>The official league whose Currency Exchange prices are traded at.</summary>
public enum ExchangeRatesLeague
{
    /// <summary>The current challenge league.</summary>
    Current,
    /// <summary>Standard.</summary>
    Standard,
}

/// <summary>How the Currency Exchange trades; these are its values without a mod (<see cref="ExchangeRateStore.Use(string, ExchangeOptions)"/>).</summary>
/// <param name="StandardPrices">The official league whose prices the Standard league here trades at.</param>
/// <param name="LeaguePrices">The official league whose prices every other league here trades at.</param>
/// <param name="OrderSlots">How many orders a player can have.</param>
/// <param name="SpreadScale">Multiplies how far from the price Faustus trades: 1% for the busiest items, up to 10% for the rarest.</param>
/// <param name="VolumeShare">How much of an item's official hourly trade an hour offers; 0: no limit.</param>
/// <param name="PatientRange">How much of the way from the market's price to the other side's an order fills with time; 1 as a live market, about 0.5 no profit
/// from the spread, 0 none.</param>
/// <param name="PatientSpeed">Divides how long such an order waits.</param>
/// <param name="CatchUpHours">How many hours away an order catches up on; 0: only the current hour.</param>
/// <param name="GoldFee">Multiplies the gold an order pays.</param>
/// <param name="MaxRateAgeDays">Older rates are not traded at.</param>
/// <param name="FaustusSpeaks">He speaks when an order is placed or filled.</param>
public sealed record ExchangeOptions(ExchangeRatesLeague StandardPrices = ExchangeRatesLeague.Standard, ExchangeRatesLeague LeaguePrices = ExchangeRatesLeague.Current,
    int OrderSlots = 10, double SpreadScale = 1, double VolumeShare = .1, double PatientRange = 1, double PatientSpeed = 1, int CatchUpHours = 168, double GoldFee = 1,
    double MaxRateAgeDays = 7, bool FaustusSpeaks = true);

/// <summary>A chat message or slash command sent by the client (<c>C->S 0x0015</c>, <see cref="GameEvents.ClientMessage"/>).</summary>
public sealed record ClientMessage(Player Player, string Text, IReadOnlyList<uint> Links)
{
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    public bool IsCommand => Text.StartsWith('/');
}

/// <summary>A cosmetic slot or skill-gem cosmetic was changed by the player (<see cref="GameEvents.CosmeticChanged"/>).</summary>
public sealed record CosmeticChange(Player Player, byte Slot, uint RecordId, uint MtxTypeHash, byte Option = 0, uint GemHash = 0)
{
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    public bool IsSkillCosmetic => GemHash != 0;
}

/// <summary>A brand-new character was committed in Auth and has not yet entered its first area (<see cref="GameEvents.CharacterCreated"/>).
/// Subscribers may inspect <see cref="CreationOptions"/> and set <see cref="StartingAreaId"/>, <see cref="StartingLevel"/>,
/// or <see cref="SuppressStartKit"/> before Auth sends S→C 0x15 / 0x13 and assigns the first area.</summary>
public sealed class CharacterCreatedContext(
    string account,
    Guid characterId,
    string name,
    GameServer.Core.Accounts.CharacterClass @class,
    string league,
    bool hardcore,
    bool ssf,
    string? leagueForm,
    IReadOnlyDictionary<string, string> creationOptions)
{
    public string Account { get; } = account;
    public Guid CharacterId { get; } = characterId;
    public string Name { get; } = name;
    public GameServer.Core.Accounts.CharacterClass Class { get; } = @class;
    public string League { get; } = league;
    public bool Hardcore { get; } = hardcore;
    public bool Ssf { get; } = ssf;
    public string? LeagueForm { get; } = leagueForm;
    public IReadOnlyDictionary<string, string> CreationOptions { get; } = creationOptions;

    /// <summary>Optional town <c>WorldAreas</c> Id (e.g. <c>"2_11_endgame_town"</c>) to assign as <c>LastTown</c> before first login.</summary>
    public string? StartingAreaId { get; set; }

    /// <summary>Optional starting character level (<c>1..100</c>) to apply before S→C 0x15 / 0x13.</summary>
    public int? StartingLevel { get; set; }

    /// <summary>When true, pre-seeds an empty save (<c>StartWeapon = null</c>, <c>Tutorial = null</c>) so the first login
    /// skips the starter weapon, starter flasks/scrolls, and opening tutorial.</summary>
    public bool SuppressStartKit { get; set; }
}

/// <summary>Result of evaluating a vendor sale quote (<see cref="GameEvents.VendorQuote"/>).</summary>
public sealed record VendorQuoteResult(
    IReadOnlyList<GameServer.Core.Protocol.Instance.Item> Rewards,
    IReadOnlyList<string> Recipes,
    string? Error = null);

/// <summary>What ended a player's life other than a hit or damage over time that the damage events report. Kills
/// outright and life losses that are not damage raise none of those events.</summary>
public enum DeathCause : byte
{
    /// <summary>Not known here: usually the last hit or damage over time the events reported.</summary>
    Unspecified,
    /// <summary>An Offering that kills whoever it affects ran out (Death Offering).</summary>
    ExpiredOffering,
    /// <summary>The target of a Link skill died.</summary>
    LinkedTargetDied,
    LifeLostOnKill,
    LifeLostOnCriticalStrike,
    /// <summary>The life a transfigured Essence Drain costs its caster.</summary>
    EssenceDrain,
    PetrifiedBlood,
    /// <summary>Damage to the player's Dark Effigy, taken by the player instead.</summary>
    DarkEffigy,
    DelveDarkness,
    /// <summary>Drowned in the Fathomless Depths.</summary>
    Drowned,
    /// <summary>A Valdo map's lethal timer ran out.</summary>
    ValdoTimer,
    /// <summary>Oba's Cursed Trove, not cleared in time.</summary>
    ObaCorruption,
}

/// <summary>The player died in an area (<see cref="GameEvents.PlayerDeath"/>), after death state and death screen presentation.</summary>
public sealed record PlayerDiedContext(Player Player, byte DeathKind, int DeathCount, bool Hardcore, uint ExperienceLost = 0)
{
    /// <summary>What took the last of the life, where no damage event tells.</summary>
    public DeathCause Cause { get; init; }
    public IPlayer ModPlayer => Program.PlayerOf(Player);
}

/// <summary>
/// Offered vendor sale items evaluated by <see cref="GameEvents.VendorRecipe"/> subscribers before built-in vendor
/// recipes and basic sale pricing run. Consumed counts reduce what later subscribers and built-in recipes see.
/// </summary>
public sealed class VendorRecipeContext
{
    readonly List<GameServer.Core.Protocol.Instance.InventoryItem> _offered;
    readonly Dictionary<uint, int> _remaining;
    readonly List<GameServer.Core.Protocol.Instance.Item> _rewards = [];
    readonly List<string> _recipes = [];

    public VendorRecipeContext(
        Player player,
        IReadOnlyList<GameServer.Core.Protocol.Instance.InventoryItem> offered,
        ItemCatalog catalog,
        Random random)
    {
        Player = player;
        Catalog = catalog;
        Random = random;
        _offered = [.. offered];
        _remaining = new Dictionary<uint, int>(_offered.Count);
        foreach (var item in _offered)
            _remaining[item.Id] = item.Item.StackSize;
    }

    public Player Player { get; }
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    public ItemCatalog Catalog { get; }
    public Random Random { get; }

    /// <summary>All items originally offered in the sale window (check <see cref="Remaining"/> for unconsumed stacks).</summary>
    public IReadOnlyList<GameServer.Core.Protocol.Instance.InventoryItem> Offered => _offered;

    /// <summary>Rewards added by custom vendor recipes so far.</summary>
    public IReadOnlyList<GameServer.Core.Protocol.Instance.Item> Rewards => _rewards;

    /// <summary>Recipe names matched so far.</summary>
    public IReadOnlyList<string> Recipes => _recipes;

    /// <summary>Remaining unconsumed stack count for the offered item <paramref name="itemId"/>.</summary>
    public int Remaining(uint itemId) => _remaining.GetValueOrDefault(itemId);

    /// <summary>Consumes <paramref name="count"/> items from offered stack <paramref name="itemId"/>; false if insufficient.</summary>
    public bool TryConsume(uint itemId, int count = 1)
    {
        if (count <= 0) return false;
        if (_remaining.GetValueOrDefault(itemId) < count) return false;
        _remaining[itemId] -= count;
        return true;
    }

    /// <summary>Atomically consumes all requested <c>(ItemId, Count)</c> entries or consumes none and returns false.</summary>
    public bool TryConsumeAll(IEnumerable<(uint ItemId, int Count)> items)
    {
        var needed = new Dictionary<uint, int>();
        foreach (var (id, count) in items)
        {
            if (count <= 0) return false;
            needed[id] = needed.GetValueOrDefault(id) + count;
        }
        if (needed.Count == 0) return false;
        foreach (var (id, count) in needed)
            if (_remaining.GetValueOrDefault(id) < count) return false;
        foreach (var (id, count) in needed)
            _remaining[id] -= count;
        return true;
    }

    /// <summary>Adds a single reward item and records the matched recipe name.</summary>
    public void AddReward(GameServer.Core.Protocol.Instance.Item item, string recipeName)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.StackSize == 0)
            throw new ArgumentOutOfRangeException(nameof(item), "Vendor recipe reward StackSize must be positive.");
        _rewards.Add(item);
        if (!string.IsNullOrWhiteSpace(recipeName)) _recipes.Add(recipeName);
    }

    /// <summary>Adds multiple reward items and records the matched recipe name once.</summary>
    public void AddRewards(IEnumerable<GameServer.Core.Protocol.Instance.Item> items, string recipeName)
    {
        ArgumentNullException.ThrowIfNull(items);
        bool any = false;
        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item.StackSize == 0)
                throw new ArgumentOutOfRangeException(nameof(items), "Vendor recipe reward StackSize must be positive.");
            _rewards.Add(item);
            any = true;
        }
        if (any && !string.IsNullOrWhiteSpace(recipeName)) _recipes.Add(recipeName);
    }
}

/// <summary>A currency item being applied to (or previewed via Hinekora's Lock on) a target item (<see cref="GameEvents.CurrencyUse"/>).</summary>
public sealed class CurrencyUseContext(
    Player player,
    GameServer.Core.Protocol.Instance.Item currency,
    GameServer.Core.Protocol.Instance.Item target,
    Random random,
    bool preview = false)
{
    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    /// <summary>The currency item being used (carries <c>TypeHash</c>, <c>GemExperience</c>, <c>ContentData</c>, etc.).</summary>
    public GameServer.Core.Protocol.Instance.Item Currency { get; } = currency;
    public GameServer.Core.Protocol.Instance.Item Target { get; } = target;
    public Random Random { get; } = random;
    /// <summary>True when computing a Hinekora's Lock foresight preview (must be pure: spend nothing and perform no side effects).</summary>
    public bool Preview { get; } = preview;
    /// <summary>Replacement target item returned by a subscriber; setting this claims the currency use.</summary>
    public GameServer.Core.Protocol.Instance.Item? Result { get; set; }
    /// <summary>Optional refusal reason; when set, blocks crafting without consuming the currency.</summary>
    public string? Refusal { get; set; }
    /// <summary>Optional client item-error code (<c>ClientStrings</c> row + 1) sent when <see cref="Refusal"/> is set.</summary>
    public ushort? ErrorCode { get; set; }
}

/// <summary>A currency craft that transformed a target item (<see cref="GameEvents.CurrencyCrafted"/>). Subscribers may
/// inspect <see cref="Before"/> and <see cref="Result"/> and assign an adjusted <see cref="Result"/> (for example,
/// preserving, revalidating, or stripping their own <see cref="GameServer.Core.Protocol.Instance.Item.ContentData"/>
/// keys across base, unique, or rarity changes).</summary>
public sealed class CurrencyCraftedContext(
    Player player,
    GameServer.Core.Protocol.Instance.Item before,
    GameServer.Core.Protocol.Instance.Item result,
    uint currencyTypeHash,
    Random random,
    GameServer.Core.Protocol.Instance.Item? currency = null,
    bool preview = false)
{
    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    /// <summary>The target item before the currency was applied.</summary>
    public GameServer.Core.Protocol.Instance.Item Before { get; } = before;
    /// <summary>The currency item applied, when crafted from an inventory/stash stack (null for virtual bench rolls).</summary>
    public GameServer.Core.Protocol.Instance.Item? Currency { get; } = currency;
    /// <summary>The <c>BaseItemTypes</c> HASH32 of the currency applied.</summary>
    public uint CurrencyTypeHash { get; } = currencyTypeHash;
    public Random Random { get; } = random;
    /// <summary>True when computing a Hinekora's Lock foresight preview (must be pure: spend nothing and perform no side effects).</summary>
    public bool Preview { get; } = preview;
    /// <summary>The transformed item; subscribers may replace it (null assignments are ignored so the item cannot be dropped).</summary>
    public GameServer.Core.Protocol.Instance.Item Result
    {
        get => _result;
        set { if (value is not null) _result = value; }
    }
    GameServer.Core.Protocol.Instance.Item _result = result;
}

/// <summary>Mod overrides for equipment hand slot compatibility (<see cref="GameEvents.EquipmentHandRules"/>).</summary>
public readonly record struct EquipmentHandRules(bool IgnoreHandConflict = false, bool TwoHandedInOffHand = false);

/// <summary>Result of storing an inventory item into a league locker via stash affinity (C→S 0x00e1, tab 0xffff).</summary>
public readonly record struct LockerAffinityResult(bool Stored, byte CellX);

/// <summary>A single rolled curio offer inside a Grand Heist display case (<see cref="HeistCurioRollContext"/>). Mods may
/// replace its <see cref="Item"/>, <see cref="Type"/>, <see cref="Category"/>, and <see cref="Label"/>.</summary>
public sealed class HeistCurioOffer(
    GameServer.Core.Protocol.Instance.Item item,
    ItemCatalog.BaseType? type,
    string category,
    string label)
{
    public GameServer.Core.Protocol.Instance.Item Item { get; set; } = item;
    public ItemCatalog.BaseType? Type { get; set; } = type;
    public string Category { get; set; } = category;
    public string Label { get; set; } = label;
}

/// <summary>Offers rolled for a Grand Heist Blueprint Curio Display Case (<see cref="GameEvents.HeistCurioRoll"/>).</summary>
public sealed class HeistCurioRollContext(
    Player player,
    int areaLevel,
    Random random,
    IList<HeistCurioOffer> offers)
{
    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    public int AreaLevel { get; } = areaLevel;
    public Random Random { get; } = random;
    public IList<HeistCurioOffer> Offers { get; } = offers;
}

/// <summary>A currency use on a supported world object whose carried and usable open-stash lookup found no matching
/// stack (<see cref="GameEvents.WorldObjectCurrencySources"/>). The requested fields name the client's use: 0x74 names
/// an exact inventory and item, 0x79 names the currency type for a repeat. Ventor's Strongbox is not asked.</summary>
public sealed class WorldObjectCurrencySourceContext(
    Player player,
    uint targetObjectId,
    uint requestedInventoryId,
    uint requestedItemId,
    uint currencyTypeHash)
{
    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    public uint TargetObjectId { get; } = targetObjectId;
    public uint InventoryId { get; } = requestedInventoryId;
    public uint ItemId { get; } = requestedItemId;
    public uint CurrencyTypeHash { get; } = currencyTypeHash;
}

/// <summary>A stack that can pay for a world-object currency use. <see cref="Consume"/> runs while the target serializes
/// its state, after the change is known to be valid and outside persistence locks on supported paths; it spends one unit
/// or returns null, then the returned action publishes that debit. Both callbacks run under the winning subscriber's
/// owner guard: a throwing lookup or Consume is skipped, and a throwing publish action is logged without aborting the
/// target's remaining post-commit sends.</summary>
public sealed class WorldObjectCurrencySource
{
    public required uint InventoryId { get; init; }
    public required GameServer.Core.Protocol.Instance.InventoryItem Stack { get; init; }
    public required Func<string, Func<Task>?> Consume { get; init; }
}

/// <summary>A capturable Bestiary beast being credited to a player (<see cref="GameEvents.BestiaryCapture"/>).
/// Setting <see cref="SuppressMenagerie"/> skips adding the beast to the Menagerie store, species history,
/// and client Menagerie notifications (including the Menagerie-full message).</summary>
public sealed class BestiaryCaptureContext(
    Player player,
    SpawnedMonster monster,
    string varietyId,
    ushort varietyRow,
    int capturableRow,
    byte level,
    bool red,
    GameServer.Core.Protocol.Instance.MonsterRarity rarity,
    (int X, int Y) position,
    string captureKey,
    int copies,
    bool isOwner)
{
    public Player Player { get; } = player;
    public IPlayer ModPlayer => Program.PlayerOf(Player);
    public SpawnedMonster Monster { get; } = monster;
    public string VarietyId { get; } = varietyId;
    public ushort VarietyRow { get; } = varietyRow;
    public int CapturableRow { get; } = capturableRow;
    public byte Level { get; } = level;
    public bool Red { get; } = red;
    public GameServer.Core.Protocol.Instance.MonsterRarity Rarity { get; } = rarity;
    public (int X, int Y) Position { get; } = position;
    public string CaptureKey { get; } = captureKey;
    public int Copies { get; } = copies;
    public bool IsOwner { get; } = isOwner;
    /// <summary>When true, the beast is not added to the Menagerie list and no Menagerie-full notice is sent.</summary>
    public bool SuppressMenagerie { get; set; }
}

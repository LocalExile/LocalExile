using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The Allflame encounters in ordinary areas (the wiki's "Overworld encounters"): Coral Nest, Cursed Treasure and
/// Brinerot Plunder. The level generator places their 3×3-tile room (ExtraTerrainFeatures 66-68, rolled by
/// <c>map_deepwater_league</c>); the server creates the room's chest and parts (Level.RoomObjects), places the bone-pile
/// spawner of the two locked chests, spawns the guards when the encounter starts, and once they are dead lets the chest be
/// opened for one Chart and ordinary chest loot (the unlocked Coral Nest opens itself: one click starts it and shatters
/// its coral). Per instance, shared by a party and kept in the instance's content state.
/// The flow, counts and trigger are guesses (G, world.db <c>deepwater_encounter_*</c>) where the client data says nothing:
/// research in the PR. The opener's buff is DeepwaterBuffs'.</summary>
internal static class DeepwaterEncounters
{
    public enum EncounterKind { CoralNest, CursedTreasure, BrinerotPlunder }
    public enum Phase { Idle, Fighting, Ready, Opened }

    enum PartKind { CrabSpawner, GolemSpawner, Lamp, Barrel, BonePile }

    sealed class Part
    {
        public required PartKind Kind { get; init; }
        public required string Type { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public float Rotation { get; init; }
        public string? Model { get; init; }
        public uint Id { get; set; }
    }

    sealed class Encounter
    {
        public required EncounterKind Kind { get; init; }
        public required int Index { get; init; }
        public required string Type { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public float Rotation { get; init; }
        public string? Model { get; init; }
        /// <summary>The chest's object id now: an opened chest is created again under a new id (Chest has no update reader).</summary>
        public uint Id { get; set; }
        public Phase Phase { get; set; }
        public List<Part> Parts { get; } = [];
        public HashSet<uint> Guards { get; } = [];
        public List<AreaPopulation.Spawn> Pending { get; } = [];
        /// <summary>The characters who opened it (one buff grant per instance and character: DeepwaterBuffs).</summary>
        public HashSet<string> Granted { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>A Coral Nest whose coral has shattered (its chest is created with <c>buff</c> 1, the shatter's end).</summary>
        public bool Shattered { get; set; }
        /// <summary>Who started it: a Coral Nest opens itself when its guards are dead, and the buff is theirs.</summary>
        public string? Starter { get; set; }
        /// <summary>Cursed Treasure's crawlers whose death beam was sent.</summary>
        public HashSet<uint> Beamed { get; } = [];
    }

    sealed class Area
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly List<Encounter> Encounters = [];
        /// <summary>The Brinerot Plunder guards (the Ducat roll on their death), read per kill.</summary>
        public readonly HashSet<uint> Brinerot = [];
    }

    static readonly RuleTable<InstanceState, Area> Areas = new();

    const string SaveKey = "Deepwater/encounters";
    const string CampaignLinkedSaveKey = "Deepwater/campaignLinkedRewards";
    // Campaign Deepwater encounter chests (Coral Nest, Cursed Treasure, Brinerot Plunder) guarantee one linked rare
    // per character in Act 3 Crematorium (4-link armour) and Act 5 Slave Pens (5-link body armour) in non-HardMode leagues.
    static readonly Dictionary<string, (int Links, bool BodyArmourOnly)> CampaignLinkedDrops = new(StringComparer.Ordinal)
    {
        ["1_3_3_1"] = (4, false),
        ["1_5_1"] = (5, true),
    };
    const string Chests = "Metadata/Chests/LeagueDeepwater/";
    const string Objects = "Metadata/Terrain/Leagues/Deepwater/Objects/";
    const string Monsters_ = "Metadata/Monsters/DeepwaterLeague/";

    static readonly (EncounterKind Kind, string Type)[] ChestTypes =
    [
        (EncounterKind.CoralNest, Chests + "GiantCoralChest"),
        (EncounterKind.CursedTreasure, Chests + "CursedTreasureChestEncounter"),
        (EncounterKind.BrinerotPlunder, Chests + "BrinerotStoresChestEncounter"),
    ];

    static readonly (PartKind Kind, string Type)[] PartTypes =
    [
        (PartKind.CrabSpawner, Objects + "CoralEncounterGiantCoralCrabSpawner"),
        (PartKind.GolemSpawner, Objects + "CoralEncounterGiantCoralGolemSpawner"),
        (PartKind.Lamp, Objects + "CursedTreasureChestEncounterLamp"),
        (PartKind.Barrel, "Metadata/Terrain/Leagues/Deepwater/BrinerotEncounter/BrinerotEmergeBarrel"),
    ];

    /// <summary>The bone piles the guards come out of: not in the rooms, the server places them (G).</summary>
    static string? BonePile(EncounterKind kind) => kind switch
    {
        EncounterKind.CursedTreasure => Objects + "CursedTreasureChestEncounterSpawner",
        EncounterKind.BrinerotPlunder => Objects + "BrinerotStoresChestEncounterSpawner",
        _ => null,
    };

    // The guards' MonsterVarieties by Id (resolved to rows at first use): Coral's golem and crabs, the crawler, the
    // Brinerots. At a barrel the ...EncounterBarrel variety (DeepwaterBrinerotEncounterBase.ot: created in its barrel,
    // `free` 1 climbs out with its shout); the plain one where that is not spawnable, and for the extras, who come in the
    // spawner's BrinerotSpawnPoof (TableMonsterSpawners 2878-2883). The barrel varieties' AbyssCantTouchThis
    // (abyss_cannot_touch_this) is a non-public stat the server does not act on.
    const string Golem = Monsters_ + "CoralGolemEncounter", Crawler = Monsters_ + "DrownedCrawlerEncounter";
    static readonly string[] Crabs = [Monsters_ + "CoconutCrabEncounter", Monsters_ + "NimbleCrabEncounter", Monsters_ + "QuillCrabEncounter"];
    static readonly string[] Brinerots = [Monsters_ + "BrinerotSpearmanEncounter", Monsters_ + "BrinerotJavelineerEncounter", Monsters_ + "BrinerotSwordsmanEncounter"];
    static readonly string[] BarrelBrinerots = [Monsters_ + "BrinerotSpearmanEncounterBarrel", Monsters_ + "BrinerotJavelineerEncounterBarrel", Monsters_ + "BrinerotSwordsmanEncounterBarrel_"];

    /// <summary>MiscAnimated <c>BrinerotSpawnPoof</c> (8226): the smoke puff and spawn sound an extra pirate comes in.</summary>
    const string SpawnPoof = "Metadata/Effects/Environment/League_Deepwater/BrinerotStoresAmbush/ambushPuff.ao";
    // G: how long the puff's effect object stays (its single "animate" clip starts the particles and the sound).
    const double PoofSeconds = 3;
    // G: how long a crawler's death beam to the chest stays.
    const double DeathBeamSeconds = 1.0;

    // The regular Ducats (BaseItemTypes 5418, 5419, 5438-5446; not 5420 "[DNT] UNUSED"): a Brinerot guard's drop.
    static readonly string[] Ducats =
    [
        "Metadata/Items/Deepwater/DeepwaterAbyssCurrency", "Metadata/Items/Deepwater/DeepwaterMercenaryCurrency",
        "Metadata/Items/Deepwater/DeepwaterBlankCurrency", "Metadata/Items/Deepwater/DeepwaterAttributeSwap",
        "Metadata/Items/Deepwater/DeepwaterItemSplit", "Metadata/Items/Deepwater/DeepwaterChartReroll",
        "Metadata/Items/Deepwater/DeepwaterSaboteur", "Metadata/Items/Deepwater/DeepwaterPantheon",
        "Metadata/Items/Deepwater/DeepwaterTatttoo", "Metadata/Items/Deepwater/DeepwaterGhostbuster",
        "Metadata/Items/Deepwater/DeepwaterEldritch",
    ];

    // G: the room is 3×3 tiles (69 cells); a part belongs to the chest within this distance. The bone pile's ring.
    const int PartRange = 50, PileNear = 8, PileFar = 12;

    static Dictionary<string, int> VarietyRows = new(StringComparer.Ordinal);
    static Dictionary<string, int> ChestItems = new(StringComparer.Ordinal);
    static Dictionary<string, StateMachineData?> States = new(StringComparer.Ordinal);
    /// <summary>MiscBeams <c>DeepwaterCrawlerDeathBeam</c> (its MiscAnimated is CursedTreasure/ondeath_beam.ao), by Id.</summary>
    static ushort? DeathBeamRow;

    public static void LoadGameData()
    {
        DeathBeamRow = null;
        foreach (var r in ClientTables.TableOrEmpty("MiscBeams"))
            if (r.Text("Id") == "DeepwaterCrawlerDeathBeam") { DeathBeamRow = (ushort)r.Index; break; }
        VarietyRows = ClientTables.TableOrEmpty("MonsterVarieties")
            .Where(r => r.Text("Id") is not null).GroupBy(r => r.Text("Id")!).ToDictionary(g => g.Key, g => g.First().Index, StringComparer.Ordinal);
        ChestItems = ClientTables.TableOrEmpty("Chests")
            .Where(r => r.Text("Id") is { } id && id.StartsWith(Chests, StringComparison.Ordinal))
            .ToDictionary(r => r.Text("Id")!, r => r.IntOrNull("__col2") ?? 0, StringComparer.Ordinal);
        var types = ChestTypes.Select(c => c.Type).Concat(PartTypes.Select(p => p.Type))
            .Concat(ChestTypes.Select(c => BonePile(c.Kind)).OfType<string>()).ToHashSet(StringComparer.Ordinal);
        States = DeepwaterLoot.StatesOf(types);
    }

    static int Setting(string key) => DeepwaterLoot.Setting(key);

    /// <summary>A guard variety's row, when the server spawns it; null (logged once) otherwise.</summary>
    static int? Variety(IModuleContext module, string id)
    {
        if (VarietyRows.TryGetValue(id, out int row) && Monsters.Find(row.ToString()) is { Supported: true }) return row;
        if (Unsupported.TryAdd(id, 0)) module.Log($"Allflame encounters: {id} is not a monster the server spawns; that guard is left out");
        return null;
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Unsupported = new(StringComparer.Ordinal);

    static bool Spawnable(string id) => VarietyRows.TryGetValue(id, out int row) && Monsters.Find(row.ToString()) is { Supported: true };

    static QuestObjectTypes.Info? Info(string type) =>
        QuestObjectTypes.Find(type) is { } info && QuestObject.CanSerialize(info.Components, States.GetValueOrDefault(type) is not null) ? info : null;

    internal static int AreaLevel(Player player) =>
        Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);

    static bool Near((int X, int Y) a, (int X, int Y) b, double distance)
    {
        long dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy <= distance * distance;
    }

    // ---- the plan ----

    /// <summary>At every entry of an ordinary area: the instance's encounters planned once (the rooms' chests and parts,
    /// the bone piles, the saved phases), then created on this connection.</summary>
    public static async Task Enter(IModuleContext module, Player player)
    {
        if (player.Instance is not { } instance || player.Layout.Level is null) return;
        Area? area = EnsureArea(module, player, planIfMissing: true);
        if (area is null) return;
        await area.Gate.WaitAsync();
        try
        {
            foreach (var e in area.Encounters)
            {
                await Create(player, e.Type, e.Id, e.X, e.Y, e.Rotation, e.Model, ChestStates(e), ShownOpened(e));
                foreach (var p in e.Parts) await Create(player, p.Type, p.Id, p.X, p.Y, p.Rotation, p.Model, PartStates(e, p), false);
            }
        }
        finally { area.Gate.Release(); }
    }

    /// <summary>Gets the instance's encounter state, rehydrating live object IDs from <see cref="InstanceState.ContentState"/>
    /// after a module hot-reload so already-spawned encounters remain interactive and proximity-triggered.</summary>
    static Area? EnsureArea(IModuleContext module, Player player, bool planIfMissing = false)
    {
        if (player.Instance is not { } instance || player.Layout.Level is null) return null;
        if (Areas.TryGetValue(instance, out var existing)) return existing;
        bool hasSaved = instance.ContentState.ContainsKey(SaveKey);
        if (!planIfMissing && !hasSaved) return null;
        var planned = Plan(module, player);
        if (planned.Count == 0) return null;
        Area area;
        lock (Areas)
        {
            if (!Areas.TryGetValue(instance, out area!))
            {
                area = Areas.GetOrCreateValue(instance);
                lock (area.Encounters) area.Encounters.AddRange(planned);
                if (!hasSaved) Keep(player, area);
            }
        }
        return area;
    }

    sealed record Saved(EncounterKind Kind, int Index, Phase Phase, string[] Granted, uint Id = 0, uint[]? PartIds = null, bool Shattered = false);

    static List<Encounter> Plan(IModuleContext module, Player player)
    {
        var layout = player.Layout;
        var lines = layout.Level?.RoomObjects ?? [];
        var encounters = new List<Encounter>();
        foreach (var o in lines)
        {
            if (ChestTypes.FirstOrDefault(c => c.Type == o.Type) is not { Type: not null } chest) continue;
            if (Info(o.Type) is not { } info)
            {
                module.Log($"Allflame encounters: {o.Type} at ({o.X}, {o.Y}) is not an object the server writes; left out");
                continue;
            }
            encounters.Add(new Encounter
            {
                Kind = chest.Kind, Index = encounters.Count, Type = o.Type, X = o.X, Y = o.Y, Rotation = o.Rotation,
                Model = string.IsNullOrEmpty(o.Model) || o.Model == info.AnimatedModel ? null : o.Model, Id = player.TakeObjectId(),
            });
        }
        if (encounters.Count == 0) return encounters;
        foreach (var o in lines)
        {
            if (PartTypes.FirstOrDefault(p => p.Type == o.Type) is not { Type: not null } part) continue;
            var owner = encounters.Where(e => Near((e.X, e.Y), (o.X, o.Y), PartRange))
                .OrderBy(e => (long)(e.X - o.X) * (e.X - o.X) + (long)(e.Y - o.Y) * (e.Y - o.Y)).FirstOrDefault();
            if (owner is null) continue;
            // A part whose type the server cannot write (no .ot data) is still a place for the guards, just not shown.
            owner.Parts.Add(new Part
            {
                Kind = part.Kind, Type = o.Type, X = o.X, Y = o.Y, Rotation = o.Rotation,
                Model = string.IsNullOrEmpty(o.Model) || o.Model == QuestObjectTypes.Find(o.Type)?.AnimatedModel ? null : o.Model,
                Id = player.TakeObjectId(),
            });
        }
        // The bone pile: PileNear-PileFar cells from the chest on a walkable cell, from the instance seed (the same spot for
        // every member).
        foreach (var e in encounters)
        {
            if (BonePile(e.Kind) is not { } pile) continue;
            var random = new Random(unchecked((int)(player.Seed * 0x9e3779b1u) ^ e.Index * 7919 ^ 0x424f4e45));
            (int X, int Y)? at = null;
            for (int t = 0; t < 64 && at is null; t++)
            {
                double angle = random.NextDouble() * Math.Tau, r = PileNear + random.NextDouble() * (PileFar - PileNear);
                int x = e.X + (int)Math.Round(Math.Cos(angle) * r), y = e.Y + (int)Math.Round(Math.Sin(angle) * r);
                if (layout.WalkableFor(x, y, 2)) at = (x, y);
            }
            at ??= layout.Near((e.X, e.Y));
            e.Parts.Add(new Part { Kind = PartKind.BonePile, Type = pile, X = at.Value.X, Y = at.Value.Y, Rotation = (float)(random.NextDouble() * Math.Tau), Id = player.TakeObjectId() });
        }
        // A re-made instance (a saved one) shows the end states; a fight that was going on starts again.
        if (player.Instance.ContentState.TryGetValue(SaveKey, out string? saved))
        {
            try
            {
                foreach (var s in JsonSerializer.Deserialize<List<Saved>>(saved) ?? [])
                    if (encounters.FirstOrDefault(e => e.Index == s.Index && e.Kind == s.Kind) is { } e)
                    {
                        e.Shattered = s.Shattered;
                        // A shattered Coral Nest cannot start again: its fight counts as won and it opens at the next tick.
                        e.Phase = s.Phase == Phase.Fighting ? (e.Shattered ? Phase.Ready : Phase.Idle) : s.Phase;
                        e.Granted.UnionWith(s.Granted);
                        if (s.Id != 0) e.Id = s.Id;
                        if (s.PartIds is { Length: > 0 } partIds)
                            for (int pi = 0; pi < e.Parts.Count && pi < partIds.Length; pi++)
                                if (partIds[pi] != 0) e.Parts[pi].Id = partIds[pi];
                    }
            }
            catch (JsonException ex) { module.Log($"Allflame encounters: the saved state is not read ({ex.Message})"); }
        }
        module.Log($"{CharacterName(player)}: Allflame encounters in {player.Layout.Id}: " + string.Join("; ", encounters.Select(e =>
            $"{e.Kind} 0x{e.Id:x} at ({e.X}, {e.Y}) {e.Phase}, parts {string.Join(", ", e.Parts.GroupBy(p => p.Kind).Select(g => $"{g.Count()} {g.Key}"))}")));
        return encounters;
    }

    static void Keep(Player player, Area area) =>
        player.Instance.ContentState[SaveKey] = JsonSerializer.Serialize(area.Encounters.Select(e =>
            new Saved(e.Kind, e.Index, e.Phase, [.. e.Granted], e.Id, [.. e.Parts.Select(p => p.Id)], e.Shattered)).ToList());

    // ---- the objects ----

    /// <summary>Whether the chest is presented opened (no nameplate, no minimap icon): opened, or a shattered coral.</summary>
    static bool ShownOpened(Encounter e) => e.Phase == Phase.Opened || e.Kind == EncounterKind.CoralNest && e.Shattered;

    static StateMachineData? ChestStates(Encounter e)
    {
        if (States.GetValueOrDefault(e.Type) is not { } states) return null;
        bool started = e.Phase != Phase.Idle, cleared = e.Phase is Phase.Ready or Phase.Opened, opened = e.Phase == Phase.Opened;
        return e.Kind switch
        {
            // buff 1: the shatter (created: at the animation's end).
            EncounterKind.CoralNest => states.Set("buff", opened || e.Shattered ? 1 : 0),
            // spawning 1: untargetable with the chains while end > -1; end -1: targetable (the chains open); ghost/buff 1: no
            // minimap icon (Cursed also untargetable).
            EncounterKind.CursedTreasure => states.Set("spawning", started ? 1 : 0).Set("end", cleared ? -1 : 0).Set("ghost", opened ? 1 : 0),
            _ => states.Set("spawning", started ? 1 : 0).Set("end", cleared ? -1 : 0).Set("buff", opened ? 1 : 0),
        };
    }

    static StateMachineData? PartStates(Encounter e, Part p)
    {
        if (States.GetValueOrDefault(p.Type) is not { } states) return null;
        bool started = e.Phase != Phase.Idle;
        return p.Kind switch
        {
            PartKind.CrabSpawner or PartKind.GolemSpawner => states.Set("triggered", started ? 1 : 0),
            // active 1: lit (on, idle); 2: out with GhostflameSurge.
            PartKind.Lamp => states.Set("active", e.Phase switch { Phase.Idle => 0, Phase.Fighting => 1, _ => 2 }),
            PartKind.Barrel => states.Set("break", started ? 1 : 0),
            _ => states,
        };
    }

    static async Task Create(Player player, string type, uint id, int x, int y, float rotation, string? model, StateMachineData? states, bool opened)
    {
        if (QuestObjectTypes.Find(type) is not { } info || !QuestObject.CanSerialize(info.Components, states is not null)) return;
        var blob = new QuestObject(x, y, info.Components, rotation, null, model, Opened: opened)
        {
            StateMachine = states,
            HideMinimapIcon = opened,
        }.Blob();
        var modPlayer = PlayerOf(player);
        if (!await global::Game.SendWorldCreate(modPlayer, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
            $"0x02bb Allflame encounter 0x{id:x} {type.Split('/')[^1]} at ({x}, {y}){(opened ? " (opened)" : "")}")) return;
        await global::Game.SendWorldRecord(modPlayer, id, InstanceProtocol.EnterWakeZone(id));
        if (info.Blocking) player.SetObjectBlocker(id, x, y, Math.Max(1, info.Size), info.ActorOrChest,
            collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(type));
    }

    static async Task SendStates(Player player, string type, uint id, StateMachineData? states, string what)
    {
        if (states is null || QuestObjectTypes.Find(type) is not { } info) return;
        int index = info.Components.ToList().IndexOf("StateMachine");
        if (index < 0) return;
        await global::Game.SendWorldRecord(PlayerOf(player), id, InstanceEntities.StateMachineUpdate(id, (byte)index, states),
            $"0x02bc Allflame encounter 0x{id:x} {type.Split('/')[^1]}: {what}");
    }

    // Every member sees the encounter's states now (the chest and its parts).
    static async Task Broadcast(Player player, Encounter e, string what)
    {
        await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), e.Id,
            member => SendStates(member, e.Type, e.Id, ChestStates(e), what));
        foreach (var p in e.Parts)
            await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), p.Id,
                member => SendStates(member, p.Type, p.Id, PartStates(e, p), what));
    }

    // ---- start ----

    /// <summary>Starts an idle encounter (under the gate): the states, and its guards queued and spawned. A Coral Nest's
    /// coral shatters as it starts (its chest is unlocked: one click opens it, and the client hides its minimap icon
    /// after that first interaction, GiantCoralChest.ot); it opens itself once its guards are dead.</summary>
    static async Task Start(IModuleContext module, Player player, Area area, Encounter e)
    {
        if (e.Phase != Phase.Idle) return;
        e.Phase = Phase.Fighting;
        e.Starter = CharacterName(player);
        e.Pending.AddRange(Guards(module, player, e));
        if (e.Kind == EncounterKind.CoralNest) e.Shattered = true;
        Keep(player, area);
        module.Log($"{CharacterName(player)}: Allflame {e.Kind} 0x{e.Id:x} at ({e.X}, {e.Y}) starts, {e.Pending.Count} guards");
        if (e.Kind == EncounterKind.CoralNest)
        {
            foreach (var p in e.Parts)
                await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), p.Id,
                    member => SendStates(member, p.Type, p.Id, PartStates(e, p), "started"));
            await SwapOpened(player, area, e, "shatter");
        }
        else
            await Broadcast(player, e, "started");
        await SpawnPending(player, area, e);
    }

    /// <summary>Replaces the encounter chest immediately with its opened/complete incarnation under a new object id
    /// (Chest has no 0x2bc update reader, matching <c>CampaignChests.Open</c>) and plays its open/shatter clip (index 0)
    /// on the new entity right away so nameplate, targetability, and minimap icon clear with zero delay.</summary>
    static async Task SwapOpened(Player player, Area area, Encounter e, string clip)
    {
        uint was = e.Id;
        e.Id = player.TakeObjectId();
        Keep(player, area);
        var members = DeepwaterLoot.Members(player).ToArray();
        int miIdx = QuestObjectTypes.Find(e.Type)?.Components.ToList().IndexOf("MinimapIcon") ?? -1;
        // For CoralNest, create_state_buff_1 jumps straight to GoToAnimationEnd() (used on re-entry); on live shatter
        // create with buff = 0 and play the shatter clip so the animation plays smoothly while Opened = true clears
        // nameplate, targetability, and minimap icon immediately.
        var states = e.Kind == EncounterKind.CoralNest
            ? States.GetValueOrDefault(e.Type)?.Set("buff", 0)
            : ChestStates(e);
        var previousView = Program.ViewOf.Value;
        try
        {
            foreach (var member in members)
            {
                if (member.Closed || member.LeavingArea || member.Instance != player.Instance) continue;
                // Each member's own object, as Enter makes it: one shared create per member would reach every client twice.
                Program.ViewOf.Value = member;
                member.RemoveBlocker(was);
                // Hide MinimapIcon before 0x02bd: DeepwaterCoral/CursedTreasure/BrinerotStores have MinimapIcons.__col3 == 0,
                // so removing a still-visible entity detaches and permanently pins its icon on the minimap/tab map.
                if (miIdx >= 0)
                    await global::Game.SendWorldRecord(PlayerOf(member), was, InstanceEntities.HideMinimapIcon(was, (byte)miIdx),
                        $"0x02bc Allflame encounter 0x{was:x} hide minimap icon");
                await global::Game.SendWorldRemoval(PlayerOf(member), was);
                await Create(member, e.Type, e.Id, e.X, e.Y, e.Rotation, e.Model, states, ShownOpened(e));
                await global::Game.SendWorldRecord(PlayerOf(member), e.Id, InstanceProtocol.AnimationUpdate(e.Id, 0, 0, 1),
                    $"0x01b2 Allflame encounter 0x{e.Id:x} plays its {clip} clip");
            }
        }
        finally
        {
            Program.ViewOf.Value = previousView;
        }
    }

    /// <summary>The smoke puff and sound an extra Brinerot comes in (the spawner's <c>triggerer.PlayEffect( BrinerotSpawnPoof )</c>):
    /// an effect object whose clip is started, removed after 3 s (G), as MapStrongboxes.SummonEffect does.</summary>
    static async Task Poof(Player player, int x, int y)
    {
        uint id = player.TakeObjectId();
        if (!await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(x, y, SpawnPoof).Blob()),
            $"0x02bb BrinerotSpawnPoof at ({x}, {y})")) return;
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), null);
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, 0, 1), null);
        global::Game.SendAfter(player, PoofSeconds, () => RemoveEffect(player, id));
    }

    /// <summary>Removes an area effect through whoever of the instance is still here (its maker may have left).</summary>
    static Task RemoveEffect(Player maker, uint id) =>
        DeepwaterLoot.Members(maker).FirstOrDefault() is { } member ? global::Game.SendWorldRemoval(member, id, null) : Task.CompletedTask;

    /// <summary>The encounter's guards (G: counts from world.db; rarity as the league's packs, magic and rare possible:
    /// 3.29.3's "rare monsters in specific Allflame encounters").</summary>
    static List<AreaPopulation.Spawn> Guards(IModuleContext module, Player player, Encounter e)
    {
        var layout = player.Layout;
        var random = new Random(unchecked((int)(player.Seed * 0x85ebca6bu) ^ e.Index * 104729));
        var spawns = new List<AreaPopulation.Spawn>();
        (int X, int Y) Spot(int x, int y, int spread)
        {
            for (int t = 0; t < 16; t++)
            {
                int px = x + random.Next(-spread, spread + 1), py = y + random.Next(-spread, spread + 1);
                if (layout.WalkableFor(px, py, 1)) return (px, py);
            }
            return layout.WalkableFor(x, y, 1) ? (x, y) : layout.Near((x, y));
        }
        void Add(string id, (int X, int Y) at)
        {
            if (Variety(module, id) is int row) spawns.Add(new(row, at.X, at.Y, DeepwaterMonsters.Rarity(random), "Allflame " + e.Kind));
        }
        int Between(string min, string max)
        {
            int lo = Setting(min), hi = Math.Max(lo, Setting(max));
            return random.Next(lo, hi + 1);
        }
        var pile = e.Parts.FirstOrDefault(p => p.Kind == PartKind.BonePile) is { } bp ? (bp.X, bp.Y) : (e.X, e.Y);
        switch (e.Kind)
        {
            case EncounterKind.CoralNest:
                foreach (var p in e.Parts.Where(p => p.Kind == PartKind.GolemSpawner)) Add(Golem, Spot(p.X, p.Y, 0));
                foreach (var p in e.Parts.Where(p => p.Kind == PartKind.CrabSpawner))
                    for (int i = Between("deepwater_encounter_coral_crabs_min", "deepwater_encounter_coral_crabs_max"); i > 0; i--)
                        Add(Crabs[random.Next(Crabs.Length)], Spot(p.X, p.Y, 3));
                break;
            case EncounterKind.CursedTreasure:
                for (int i = Between("deepwater_encounter_cursed_min", "deepwater_encounter_cursed_max"); i > 0; i--)
                    Add(Crawler, Spot(pile.Item1, pile.Item2, 4));
                break;
            case EncounterKind.BrinerotPlunder:
                foreach (var p in e.Parts.Where(p => p.Kind == PartKind.Barrel))
                {
                    int kind = random.Next(Brinerots.Length);
                    Add(Spawnable(BarrelBrinerots[kind]) ? BarrelBrinerots[kind] : Brinerots[kind], Spot(p.X, p.Y, 0));
                }
                for (int i = Between("deepwater_encounter_brinerot_extra_min", "deepwater_encounter_brinerot_extra_max"); i > 0; i--)
                    Add(Brinerots[random.Next(Brinerots.Length)], Spot(pile.Item1, pile.Item2, 4));
                break;
        }
        return spawns;
    }

    // As MapStrongboxes.SpawnPending: at the area level, aggressive, each guard kept as it spawns, with its entrance
    // (DeepwaterEntrances: the golem's reviving, the crabs' Emerge, a barrel pirate's free after its barrel broke in
    // Start's states); an extra Brinerot comes in its puff. The crawlers' entrance is the client's own (on_spawned_alive).
    static async Task SpawnPending(Player player, Area area, Encounter e)
    {
        byte level = (byte)AreaLevel(player);
        while (e.Pending.Count > 0 && !player.Closed && !player.LeavingArea)
        {
            var spawn = e.Pending[0];
            if (Monsters.Find(spawn.Variety.ToString()) is not { } variety)
            {
                e.Pending.RemoveAt(0);
                continue;
            }
            var entrance = DeepwaterEntrances.Of(variety);
            uint id = await SpawnMonster(player, variety, level, spawn.Rarity, spawn.X, spawn.Y,
                unrisen: DeepwaterEntrances.Unrisen(entrance), alone: false, shape: DeepwaterEntrances.Shape(entrance),
                owned: (_, monster) => monster.Aggro = true);
            if (id == 0) return;
            e.Guards.Add(id);
            if (e.Kind == EncounterKind.BrinerotPlunder) lock (area.Brinerot) area.Brinerot.Add(id);
            e.Pending.RemoveAt(0);
            if (entrance is not (DeepwaterEntrances.Entrance.None or DeepwaterEntrances.Entrance.Framework))
                await DeepwaterEntrances.Play(player, id, entrance, $"Allflame {e.Kind} guard");
            else if (e.Kind == EncounterKind.BrinerotPlunder) await Poof(player, spawn.X, spawn.Y);
        }
    }

    /// <summary>A Cursed Treasure crawler's death: DeepwaterCrawlerDeathBeam from its corpse to the chest (MiscBeams by
    /// Id; no .ot names it, so it is the server's beam, G), gone after 1 s (G). Once per crawler.</summary>
    static async Task DeathBeam(Player player, Encounter e, uint crawler, SpawnedMonster m)
    {
        if (DeathBeamRow is not ushort row || !e.Beamed.Add(crawler)) return;
        var at = m.Walk.Position(AreaTime(player));
        uint id = player.TakeObjectId();
        if (!await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
            new BeamEffectObject(at.X, at.Y, crawler, e.X * BeamEffectObject.WorldPerCell, e.Y * BeamEffectObject.WorldPerCell, e.Id, row).Blob()),
            $"0x02bb DeepwaterCrawlerDeathBeam 0x{id:x} from crawler 0x{crawler:x} to the chest 0x{e.Id:x}")) return;
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), null);
        global::Game.SendAfter(player, DeathBeamSeconds, () => RemoveEffect(player, id));
    }

    // ---- tick ----

    /// <summary>Each tick: a player near an idle locked chest starts it (G: proximity, the chests are <c>locked</c>); the
    /// fights' queued guards spawn; a fight whose guards are all dead is cleared. Without an encounter due (a fight, or an
    /// idle locked chest in reach) it costs a table lookup and a walk over the area's few encounters, with no allocation.</summary>
    public static async Task Tick(IModuleContext module, Player player)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || EnsureArea(module, player) is not { } area) return;
        (int X, int Y)? at = null;
        int radius = 0;
        List<Encounter>? due = null;
        lock (area.Encounters)
            foreach (var e in area.Encounters)
            {
                if (e.Phase == Phase.Idle && e.Kind != EncounterKind.CoralNest)
                {
                    if (at is null) (at, radius) = (player.Walk.Position(AreaTime(player)), Setting("deepwater_encounter_trigger_radius"));
                    if (!Near(at.Value, (e.X, e.Y), radius)) continue;
                }
                // A cleared Coral Nest opens itself (its one click started it).
                else if (e.Phase != Phase.Fighting && !(e.Phase == Phase.Ready && e.Kind == EncounterKind.CoralNest)) continue;
                (due ??= []).Add(e);
            }
        if (due is null) return;
        at ??= player.Walk.Position(AreaTime(player));
        if (radius == 0) radius = Setting("deepwater_encounter_trigger_radius");
        await area.Gate.WaitAsync();
        try
        {
            foreach (var e in due)
            {
                if (e.Phase == Phase.Idle && e.Kind != EncounterKind.CoralNest && Near(at.Value, (e.X, e.Y), radius)) await Start(module, player, area, e);
                if (e.Phase == Phase.Ready && e.Kind == EncounterKind.CoralNest)
                {
                    await Open(module, Opener(player, e), area, e);
                    continue;
                }
                if (e.Phase != Phase.Fighting) continue;
                if (e.Pending.Count > 0) await SpawnPending(player, area, e);
                if (e.Pending.Count > 0) continue;
                bool alive = false;
                foreach (uint id in e.Guards)
                {
                    if (!player.Area.Monsters.TryGetValue(id, out var m)) continue;
                    if (!m.Dead && m.Life > 0) alive = true;
                    else if (e.Kind == EncounterKind.CursedTreasure && !e.Beamed.Contains(id)) await DeathBeam(player, e, id, m);
                }
                if (alive) continue;
                if (!player.Instance.SetState($"Deepwater/encounter/{e.Index}/ready")) continue;
                e.Phase = Phase.Ready;
                Keep(player, area);
                module.Log($"{CharacterName(player)}: Allflame {e.Kind} 0x{e.Id:x} cleared ({e.Guards.Count} guards)");
                await Broadcast(player, e, "cleared");
                if (e.Kind == EncounterKind.CoralNest) await Open(module, Opener(player, e), area, e);
            }
        }
        finally { area.Gate.Release(); }
    }

    // ---- use and open ----

    /// <summary>C→S 0x24 on an encounter's chest: the Coral Nest starts at its first use (it is not <c>locked</c>; it opens
    /// itself when its guards are dead), and a cleared chest opens; anything else ends the action. False when the object
    /// is no encounter's chest.</summary>
    public static async Task<bool> Use(IModuleContext module, Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (EnsureArea(module, player) is not { } area) return false;
        Encounter? e;
        lock (area.Encounters) e = area.Encounters.FirstOrDefault(x => x.Id == use.TargetId);
        if (e is null) return false;
        // All three encounter chests are targetable when Idle (spawning=0); clicking an Idle Brinerot Plunder or
        // Cursed Treasure starts the ambush just like proximity does, and clicking a Ready chest opens it.
        bool usable = (e.Phase is Phase.Ready or Phase.Idle) && e.Id == use.TargetId;
        if (!usable || player.PlayerLife == 0 || player.Closed || player.LeavingArea || QuestObjectTypes.Find(e.Type) is not { } info)
        {
            await DeepwaterLoot.EndAction(player);
            return true;
        }
        int reach = Math.Max(1, info.Size) + 2;
        if (!TryBeginObjectWalk(player, requestedAt, e.X, e.Y, reach, out var walk)) return true;
        var (action, start, here, _, arrive) = walk;
        if (!use.Started)
            await global::Game.SendWorldRecord(PlayerOf(player), player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, e.X, e.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: e.Id));
        if (arrive > start) await AreaDelay(player, arrive - start);
        await area.Gate.WaitAsync();
        try
        {
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0
                || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (e.X, e.Y), reach)) return true;
            if (e.Phase == Phase.Idle) await Start(module, player, area, e);
            else if (e.Phase == Phase.Ready) await Open(module, player, area, e);
        }
        finally
        {
            area.Gate.Release();
            await DeepwaterLoot.EndAction(player, action);
        }
        return true;
    }

    /// <summary>GameEvents.ChestsOpened (a warcry, the caster mastery: 3.29.1's fix): the cleared chests in the radius open,
    /// and an idle Coral Nest starts (G).</summary>
    public static async Task OpenNear(IModuleContext module, Player player, (int X, int Y) at, int radius)
    {
        if (EnsureArea(module, player) is not { } area) return;
        await area.Gate.WaitAsync();
        try
        {
            foreach (var e in area.Encounters.ToArray())
            {
                if (!Near(at, (e.X, e.Y), radius)) continue;
                if (e.Phase == Phase.Ready) await Open(module, player, area, e);
                else if (e.Phase == Phase.Idle && e.Kind == EncounterKind.CoralNest) await Start(module, player, area, e);
            }
        }
        finally { area.Gate.Release(); }
    }

    /// <summary>Who opens a cleared Coral Nest: the member who started it, else this connection's player.</summary>
    static Player Opener(Player player, Encounter e)
    {
        if (e.Starter is { } starter)
            foreach (var member in DeepwaterLoot.Members(player))
                if (string.Equals(CharacterName(member), starter, StringComparison.OrdinalIgnoreCase)) return member;
        return player;
    }

    /// <summary>Opens a cleared chest (under the gate, one opener): one Chart and the chest's ordinary loot, and the chest
    /// presented opened: a pirate chest plays its open clip and is created again opened after it (SwapAfterClip); a
    /// Coral Nest's chest was already swapped for its shattered self when it started.</summary>
    static async Task Open(IModuleContext module, Player player, Area area, Encounter e)
    {
        if (e.Phase != Phase.Ready || !player.Instance.SetState($"Deepwater/encounter/{e.Index}/opened")) return;
        uint was = e.Id;
        e.Phase = Phase.Opened;
        e.Granted.Add(CharacterName(player));
        Keep(player, area);
        foreach (var p in e.Parts)
            await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), p.Id,
                member => SendStates(member, p.Type, p.Id, PartStates(e, p), "opened"));
        bool alreadyShattered = e.Kind == EncounterKind.CoralNest && e.Shattered;
        if (e.Kind != EncounterKind.CoralNest) await SwapOpened(player, area, e, "open");
        else if (!e.Shattered)
        {
            // Cleared under the old two-click flow (a saved instance): it shatters now.
            e.Shattered = true;
            await SwapOpened(player, area, e, "shatter");
        }
        var drops = Loot(player, e);
        module.Log($"{CharacterName(player)}: Allflame {e.Kind} 0x{was:x} opened (now 0x{e.Id:x}): {string.Join(", ", drops.Select(d => d.Type.Name))}");
        int size = QuestObjectTypes.Find(e.Type)?.Size ?? 1;
        double dropDelay = alreadyShattered
            ? ChestAnimations.ChestDropDelaySeconds
            : ChestAnimations.AllflameOpenDropDelaySeconds;
        await DeepwaterLoot.Drop(player, e.X, e.Y, size, $"Allflame {e.Kind} 0x{e.Id:x}", drops,
            dropDelay, ChestAnimations.ChestFountainIntervalSeconds);
        await DeepwaterBuffs.Grant(module, player, e.Kind);
    }

    /// <summary>One Chart (uniform over the three biomes, G; its level, rarity, affixes and room are DeepwaterCharts') at this
    /// area's level) and the Chests row's <c>__col2</c> ordinary items (G: read as the item count; Coral 5, Cursed 3,
    /// Brinerot 2). No Sulphur and no Cursed Ducats: their sources are Charts and Voyages.</summary>
    static List<ItemDrops.Drop> Loot(Player player, Encounter e)
    {
        var catalog = ItemsFor(player);
        int level = AreaLevel(player);
        var drops = new List<ItemDrops.Drop>();
        var rng = AreaRng(player);
        var charts = DeepwaterCharts.Bases.Select(catalog.Find).OfType<ItemCatalog.BaseType>().Where(t => t.Supported).ToArray();
        if (charts.Length > 0)
        {
            var chart = charts[rng.Next(charts.Length)];
            drops.Add(new(DeepwaterCharts.Create(player, chart, level, null, rng), chart));
        }
        int count = ChestItems.GetValueOrDefault(e.Type);
        if (count > 0 && Environment.GetEnvironmentVariable("Game_DROPS") != "0")
            drops.AddRange(DropsFor(player).Container(level, count, 0, rng));
        if (Environment.GetEnvironmentVariable("Game_DROPS") != "0"
            && !LeagueFor(player).HardMode
            && CampaignLinkedDrops.TryGetValue(player.Layout.Id, out var guarantee))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in DeepwaterLoot.Members(player).Prepend(player))
            {
                string name = CharacterName(member);
                if (string.IsNullOrEmpty(name) || !seen.Add(name)) continue;
                if (HasClaimedCampaignLinkedDrop(name, player.Layout.Id)) continue;
                if (RollCampaignLinkedRare(player, level, guarantee.Links, guarantee.BodyArmourOnly, rng) is { } linked
                    && TryClaimCampaignLinkedDrop(name, player.Layout.Id))
                    drops.Add(linked);
            }
        }
        return drops;
    }

    static bool HasClaimedCampaignLinkedDrop(string character, string areaId) =>
        CharacterSaves.ModuleData(character, CampaignLinkedSaveKey) is { Length: > 0 } existing
        && existing.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(areaId, StringComparer.Ordinal);

    static bool TryClaimCampaignLinkedDrop(string character, string areaId) =>
        CharacterSaves.ChangeModuleData(character, CampaignLinkedSaveKey, existing =>
        {
            var claimed = string.IsNullOrWhiteSpace(existing)
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(existing.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);
            if (!claimed.Add(areaId)) return null;
            return string.Join(',', claimed.OrderBy(s => s, StringComparer.Ordinal));
        });

    static ItemDrops.Drop? RollCampaignLinkedRare(Player player, int level, int links, bool bodyArmourOnly, Random rng)
    {
        ItemDrops.Drop? rolled = null;
        var dropEngine = DropsFor(player);
        int attempts = bodyArmourOnly ? 24 : 4;
        for (int i = 0; i < attempts; i++)
        {
            var candidate = dropEngine.RollRareArmour(level, MonsterRarity.Rare, rng, inMap: false);
            if (candidate is null) continue;
            if (bodyArmourOnly && candidate.Type.Class != "Body Armour") continue;
            rolled = candidate;
            break;
        }
        var catalog = ItemsFor(player);
        if (rolled is null)
        {
            var fallback = catalog.All
                .Where(t => ItemDrops.Droppable(t) && t.CanBeMirrored && t.DropLevel <= level
                    && t.Components.Contains("Sockets") && !t.HasOneSocket
                    && (bodyArmourOnly ? t.Class == "Body Armour" : t.Class is "Body Armour" or "Helmet" or "Gloves" or "Boots"))
                .ToList();
            if (fallback.Count == 0) return null;
            var type = fallback[rng.Next(fallback.Count)];
            int ilvl = Math.Clamp(level + 2, 1, 100);
            var raw = ItemCatalog.Create(type, random: rng) with { ItemLevel = (byte)ilvl };
            raw = RollsFor(player).Roll(raw, ItemRarity.Rare, rng) with { Identified = false };
            rolled = new(raw, type);
        }
        var reqs = catalog.Requirements(rolled.Type);
        var sockets = new ItemSocket[links];
        for (int i = 0; i < links; i++)
            sockets[i] = new ItemSocket(SocketColours.Roll(reqs, rolled.Item.ItemLevel, rolled.Item.Quality, rng));
        return new(rolled.Item with { Sockets = sockets, Links = [(byte)links] }, rolled.Type);
    }

    // ---- drops ----

    /// <summary>GameEvents.Drops: a Brinerot Plunder guard drops a random Ducat at <c>deepwater_encounter_ducat_chance</c>
    /// percent (G; a plain drop, Ducat crafting is not built). Per kill: one table lookup and a set test.</summary>
    public static void Drops(DropRoll roll)
    {
        if (roll.Monster.ObjectId == 0 || roll.Player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area)) return;
        lock (area.Brinerot) if (!area.Brinerot.Remove(roll.Monster.ObjectId)) return;
        var rng = AreaRng(roll.Player);
        if (rng.Next(100) < Setting("deepwater_encounter_ducat_chance")) roll.Items.Add(Ducats[rng.Next(Ducats.Length)]);
    }

    /// <summary>The instance's encounters for /state.</summary>
    public static void State(Player player, JsonObject json)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area)) return;
        lock (area.Encounters)
            json["deepwaterEncounters"] = new JsonArray([.. area.Encounters.Select(e => (JsonNode)new JsonObject
            {
                ["kind"] = e.Kind.ToString(), ["id"] = e.Id, ["x"] = e.X, ["y"] = e.Y, ["phase"] = e.Phase.ToString(),
                ["guards"] = e.Guards.Count, ["pending"] = e.Pending.Count,
                ["parts"] = new JsonArray([.. e.Parts.Select(p => (JsonNode)$"{p.Kind} 0x{p.Id:x} ({p.X}, {p.Y})")]),
                ["granted"] = new JsonArray([.. e.Granted.Select(g => (JsonNode)g)]),
            })]);
    }
}

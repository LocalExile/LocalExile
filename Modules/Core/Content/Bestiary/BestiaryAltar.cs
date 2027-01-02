using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// The Menagerie's Blood Altar: the altar object the Menagerie's entrance room names (<c>MenagerieCraftingBench</c>, a server
/// object line the client does not spawn), its window (<see cref="InstanceBestiary.AltarUi"/>), the account's captured beasts
/// and unlocked recipes sent to the client, and the crafts (C→S <see cref="InstanceBestiary.CraftId"/>). A craft takes its
/// beasts (<see cref="BestiaryRecipes.Pick"/>) and the altar item together; of what it makes, the first item stays in the
/// altar's slot (when the craft leaves it empty) and every other item drops on the ground beside the altar.
/// </summary>
public static class BestiaryAltar
{
    public const string Type = "Metadata/Terrain/Missions/Hideouts/Objects/MenagerieCraftingBench";
    const string Model = "Metadata/Terrain/Doodads/Leagues/Bestiary/Bestiary_Altar.ao";
    public const string ImprintType = "Metadata/Items/Currency/CurrencyImprint";
    public const string ImprintIdKey = "Bestiary/ImprintId";
    const string Window = "bestiary-altar";

    /// <summary>The client's BestiaryCrafting inventory row (2 × 4), the item the altar works on.</summary>
    public const byte Slot = 31;

    /// <summary>C→S 0x021f (framed in <see cref="InstanceProtocol"/>: u8 count, count × u16 LE beast wireId): manual
    /// Blood Altar beast slot overrides (<c>0x140b77ff0</c> → <c>0x142174120</c>); count 0 clears overrides.</summary>
    public const ushort SelectBeastsId = 0x021f;

    /// <summary>C→S 0x00ef (8 bytes, framed in <see cref="ClientPackets"/>: u32 BE itemId, u8 flag, u8 intoAltar):
    /// Ctrl+click quick-move between player inventory and <c>BestiaryCrafting</c> row 31 (<c>0x14030e970</c> → <c>0x14216e920</c>).</summary>
    public const ushort QuickMoveId = 0x00ef;
    public const int QuickMoveLength = 8;

    /// <summary>Where entrance.arm puts the altar on the Menagerie_Hub grid (line (252,390) + room offset (230,230)),
    /// used when the generated level has no room objects.</summary>
    static readonly (int X, int Y, float Rotation) Fallback = (482, 620, 4.712389f);

    sealed class Altar
    {
        public uint Id;
        /// <summary>Every altar object this instance was given (the client keeps each one created): a click on any of them
        /// is the altar's.</summary>
        public HashSet<uint> Ids = [];
        public float Rotation;
        public string Model = "";
        public IReadOnlyList<string> Components = [];
        public int States;
        /// <summary>True while the altar's InteractionAction is disabled and Transitionable is in state 2.</summary>
        public bool Sealed;
        public bool GatesActive;
        /// <summary>The ritual environment/permission overlay is up for this instance's clients.</summary>
        public bool PresentationActive;
        /// <summary>InteractionAction (0/1) and Transitionable (1/2) component indices.</summary>
        public byte InteractionIndex, TransitionIndex;
        public int X, Y;
        /// <summary>The four MenagerieCraftSpawner cells (entrance.arm's lines around the altar), one per released beast.</summary>
        public List<(int X, int Y)> Gates = [];
        /// <summary>The six arena gate fixtures (ArenaGate, 4 ArenaSpawnerGate, PitGateTransition), parallel to MenagerieFixtures.</summary>
        public uint[] FixtureIds = new uint[MenagerieFixtures.Length];
        public List<uint> LegacyRetireIds = [];
        /// <summary>True when restoring a legacy sealed base snapshot whose clickable altar object had been removed
        /// and replaced by a plain Stand doodad.</summary>
        public bool NeedsAltarCreate;
        public Ritual? Active;
    }

    /// <summary>A craft in progress: the beasts released from the gates, which must all die before the altar works.</summary>
    sealed class Ritual(IModuleContext module, Player owner, BestiaryRecipes.Recipe recipe,
        IReadOnlyList<BestiaryCaptures.Beast> picked, IReadOnlySet<ulong> spared)
    {
        public readonly Guid Id = Guid.NewGuid();
        public readonly IModuleContext Module = module;
        public readonly Player Owner = owner;
        public readonly BestiaryRecipes.Recipe Recipe = recipe;
        public readonly IReadOnlyList<BestiaryCaptures.Beast> Picked = picked;
        public readonly IReadOnlyList<ulong> BeastIds = [.. picked.Select(b => b.Id)];
        public readonly IReadOnlySet<ulong> Spared = spared;
        public readonly HashSet<uint> Alive = [];
        public readonly List<uint> Daemons = [];
        /// <summary>Beasts are still being released from the gates: the ritual holds the altar and cannot finish early.</summary>
        public bool Spawning = true;
        /// <summary>The last beast is dead and the altar is resolving: the ritual still holds the altar.</summary>
        public bool Ending;
    }

    const string SpawnerType = "Metadata/Monsters/LeagueBestiary/Spawners/MenagerieCraftSpawner";
    const string ArenaGateType = "Metadata/Terrain/Leagues/Bestiary/Objects/ArenaGate";
    const string ArenaSpawnerGateType = "Metadata/Terrain/Leagues/Bestiary/Objects/ArenaSpawnerGate";
    const string PitGateType = "Metadata/Terrain/Mountain/Arena/Pit/Objects/PitGateTransition";
    sealed record Fixture(string Type, int X, int Y, float Rotation, bool Blockage, byte TransitionIndex, byte InteractionIndex, int Blocker, string[] FallbackComponents);
    // Component orders from object_types: ArenaGate(5), ArenaSpawnerGate(5), PitGateTransition(6).
    static readonly Fixture[] MenagerieFixtures =
    [
        new(ArenaGateType, 483, 552, 0f, true, 3, 0, 12, ["Positioned", "BaseEvents", "Animated", "Transitionable", "TriggerableBlockage"]),
        new(ArenaSpawnerGateType, 443, 578, 0f, true, 4, 0, 12, ["Positioned", "BaseEvents", "Animated", "TriggerableBlockage", "Transitionable"]),
        new(ArenaSpawnerGateType, 522, 578, 0f, true, 4, 0, 12, ["Positioned", "BaseEvents", "Animated", "TriggerableBlockage", "Transitionable"]),
        new(ArenaSpawnerGateType, 440, 660, 0f, true, 4, 0, 12, ["Positioned", "BaseEvents", "Animated", "TriggerableBlockage", "Transitionable"]),
        new(ArenaSpawnerGateType, 522, 663, 0f, true, 4, 0, 12, ["Positioned", "BaseEvents", "Animated", "TriggerableBlockage", "Transitionable"]),
        new(PitGateType, 482, 539, 0f, false, 1, 5, 12, ["Positioned", "Transitionable", "BaseEvents", "Animated", "MinimapIcon", "InteractionAction"]),
    ];
    /// <summary>The spawners' offsets from the altar on the Menagerie_Hub grid (entrance.arm lines around the altar), used
    /// when the level has no room objects.</summary>
    static readonly (int X, int Y)[] GateOffsets = [(-51, 50), (52, -49), (-49, -50), (50, 52)];
    const double EffectSeconds = 2.5;
    const byte BestiaryCraftingInventory = 0x20;
    const ushort MenagerieBattleEnvironment = 770;
    const string RitualEnvironmentKey = "bestiary-altar";
    const ushort BloodAltarNpcRow = 176;
    const ushort AltarVoiceStart1 = 1967, AltarVoiceStart2 = 1968, AltarVoiceSuccess1 = 1969, AltarVoiceSuccess2 = 1970;
    static readonly ConditionalWeakTable<GameArea, Altar> Altars = new();
    static readonly ConditionalWeakTable<Player, SemaphoreSlim> SyncGates = new();
    static volatile bool unloaded;
    static int syncGeneration;
    sealed class Selection(ushort[] wireIds)
    {
        public readonly ushort[] WireIds = wireIds;
        public readonly List<uint> Actors = [];
    }
    static readonly object PreviewsLock = new();
    static ConditionalWeakTable<Player, Selection> Previews = new();

    public static bool InMenagerie(Player player) => player.Layout.Id == WaypointCatalog.MenagerieHub;

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    /// <summary>Per-connection keys in <see cref="InstanceState.ContentState"/> so the one-time 0x21b sync and sent
    /// beast ids survive module hot-reloads without pinning the module ALC or duplicating the client's beast
    /// list.</summary>
    const string SyncedTrackedMarker = "2";
    static string SyncKey(Player player) => $"Bestiary/Synced/{player.VitalsSessionId:N}";
    static string SentBeastsKey(Player player) => $"Bestiary/SentBeasts/{player.VitalsSessionId:N}";
    static bool IsSynced(Player player) => player.Instance?.ContentState.ContainsKey(SyncKey(player)) == true;
    static bool IsSyncedTracked(Player player) =>
        player.Instance?.ContentState.TryGetValue(SyncKey(player), out string? v) == true && v == SyncedTrackedMarker;
    static bool MarkSynced(Player player) =>
        player.Instance?.ContentState.TryAdd(SyncKey(player), SyncedTrackedMarker) == true;
    static bool IsSyncGeneration(int gen) => !unloaded && Volatile.Read(ref syncGeneration) == gen;
    static SemaphoreSlim SyncGateFor(Player player) => SyncGates.GetValue(player, static _ => new(1, 1));

    static HashSet<ulong> LoadSentBeasts(Player player)
    {
        if (player.Instance?.ContentState.TryGetValue(SentBeastsKey(player), out string? text) != true
            || string.IsNullOrEmpty(text))
            return [];
        try { return JsonSerializer.Deserialize<HashSet<ulong>>(text) ?? []; }
        catch (JsonException) { return []; }
    }

    static void SaveSentBeasts(Player player, HashSet<ulong> sent)
    {
        if (player.Instance is not { } instance) return;
        if (sent.Count == 0) instance.ContentState.TryRemove(SentBeastsKey(player), out _);
        else instance.ContentState[SentBeastsKey(player)] = JsonSerializer.Serialize(sent);
    }

    static void RemoveSyncKeys(Player player)
    {
        if (player.Instance is not { } instance) return;
        instance.ContentState.TryRemove(SyncKey(player), out _);
        instance.ContentState.TryRemove(SentBeastsKey(player), out _);
    }

    static async Task ClearSyncState(Player player)
    {
        if (unloaded)
        {
            RemoveSyncKeys(player);
            return;
        }
        int gen = Volatile.Read(ref syncGeneration);
        var gate = SyncGateFor(player);
        await gate.WaitAsync();
        try
        {
            if (unloaded || Volatile.Read(ref syncGeneration) == gen)
                RemoveSyncKeys(player);
        }
        finally { gate.Release(); }
    }

    /// <summary>Everyone in the player's instance who can still be sent to (the player first when still there).</summary>
    static List<Player> Clients(Player player) => [.. player.Instance.PlayersExcept(player.Id).Prepend(player)
        .Where(c => Current(c) && ReferenceEquals(c.Instance, player.Instance)).Distinct()];

    /// <summary>A ritual holds the altar while its crafter is here and beasts are still spawning, alive, or resolving.</summary>
    static bool Busy(Player player, Ritual ritual) =>
        Current(ritual.Owner) && (ritual.Spawning || ritual.Ending || ritual.Alive.Any(id => Living(player, id)));

    /// <summary>Lazily restores the Menagerie altar from <see cref="InstanceState.ContentState"/> after a module reload.</summary>
    static Altar? AltarFor(Player player)
    {
        if (!InMenagerie(player)) return null;
        if (Altars.TryGetValue(player.Area, out var altar)) return altar;
        if (Restore(player) is not { } kept) return null;
        Altars.AddOrUpdate(player.Area, kept);
        return kept;
    }

    static async Task TryWorldRemoval(Player player, uint id, string log)
    {
        try { await SendWorldRemoval(player, id, log); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
    }

    static void ClearBlockers(IReadOnlyList<Player> clients, uint id)
    {
        foreach (var client in clients) client.RemoveBlocker(id);
    }

    static async Task MigrateLegacyAltar(Player player, Altar altar)
    {
        if (altar.LegacyRetireIds.Count > 0)
        {
            var clients = Clients(player);
            foreach (uint legacyId in altar.LegacyRetireIds)
            {
                ClearBlockers(clients, legacyId);
                await TryWorldRemoval(player, legacyId, $"[bestiary] retire legacy Blood Altar/gate object 0x{legacyId:x}");
            }
            altar.LegacyRetireIds.Clear();
            Keep(player, altar);
        }
        if (altar.NeedsAltarCreate || altar.Id == 0)
        {
            altar.NeedsAltarCreate = false;
            altar.Sealed = false;
            await CreateAltarObject(player, altar);
        }
        if (altar.FixtureIds.Any(id => id == 0))
            await CreateArenaFixtures(player, altar);
    }

    static async Task RecoverIdleAltar(Player player, Altar altar)
    {
        if (altar.Active is not null) return;
        await MigrateLegacyAltar(player, altar);
        await RefundPersistedReservation(player);
        if (!altar.Sealed && !altar.GatesActive && !altar.PresentationActive) return;
        if (altar.Sealed) await SetSealed(player, altar, false);
        if (altar.GatesActive) await SetArenaGates(player, altar, closed: false);
        await EndRitualPresentation(player, altar);
        await ClearHub(player);
    }

    /// <summary>Module load: re-enables sync state tracking after a prior <see cref="Clear"/>.</summary>
    internal static void Prepare() => unloaded = false;

    /// <summary>Module unload: release active ritual blockers, remove preview monsters and drop host references.</summary>
    public static void Clear()
    {
        unloaded = true;
        Interlocked.Increment(ref syncGeneration);
        foreach (var (_, altar) in Altars)
        {
            if (altar.Active is not { } ritual) continue;
            ritual.Spawning = false;
            altar.Active = null;
            if (ritual.Owner.Instance is null) continue;
            foreach (var c in Clients(ritual.Owner))
                foreach (var (id, gate) in altar.FixtureIds.Select((id, i) => (id, MenagerieFixtures[i])))
                    if (gate.Blockage) c.RemoveBlocker(id);
        }
        List<(Player Player, uint[] Ids)> snapshot = [];
        lock (PreviewsLock)
        {
            foreach (var (player, selection) in Previews)
                snapshot.Add((player, [.. selection.Actors]));
            Previews = new();
        }
        foreach (var (player, ids) in snapshot)
        {
            if (player.Area is not { } area) continue;
            foreach (uint id in ids)
            {
                if (area.Monsters.Remove(id, out var monster)) { monster.Dead = true; monster.Life = 0; ++monster.ActionGeneration; }
                area.DormantRoster.Remove(id);
                player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
                if (!player.Closed && player.Connection.PlayerSent)
                    _ = TryWorldRemoval(player, id, "[bestiary] Blood Altar preview removed on module unload");
            }
        }
        Altars.Clear();
        SyncGates.Clear();
    }

    static bool Offered(Player player, BestiaryRecipes.Recipe recipe) =>
        recipe.For(LeagueFor(player).HardMode);

    // ---- the altar object --------------------------------------------------------------------------------------------

    /// <summary>GameEvents.AreaGenerated: creates the altar where the Menagerie's room line puts it.</summary>
    public static async Task Place(Player player)
    {
        if (!InMenagerie(player) || Altars.TryGetValue(player.Area, out _)) return;
        // A module reload forgets its table, not the instance: the altar it already placed is taken back, not placed again.
        if (Restore(player) is { } kept)
        {
            Altars.AddOrUpdate(player.Area, kept);
            await MigrateLegacyAltar(player, kept);
            if (kept.Sealed || kept.GatesActive || kept.PresentationActive)
                await RecoverIdleAltar(player, kept);
            Console.WriteLine($"[bestiary] Blood Altar 0x{kept.Id:x} taken back from the instance ({kept.Ids.Count} object(s))");
            return;
        }
        var line = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects.FirstOrDefault(o => o.Type == Type);
        var (x, y, rotation) = line is { } o ? (o.X, o.Y, o.Rotation) : Fallback;
        string model = line is { Model.Length: > 0 } withModel ? withModel.Model : Model;
        // MenagerieCraftingBench: Positioned, BaseEvents, Animated, InteractionAction, Transitionable, StateMachine (no shared
        // states), MinimapIcon. Transitionable is outside HideoutObject's set, so it is written as a QuestObject
        // (Transitionable state 1, untransitioned: the type's on_untransition keeps it targetable).
        if (HideoutCatalog.TypeOf(Type) is not var (components, _)
            || !QuestObject.CanSerialize(components, haveStateMachine: true))
        {
            Console.WriteLine($"[bestiary] {player.Connection.Remote} Blood Altar: {Type} cannot be written "
                + $"({(HideoutCatalog.TypeOf(Type) is var (c, _) ? string.Join(", ", c) : "unknown type")}); the altar is not placed");
            return;
        }
        var spawners = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects.Where(o => o.Type == SpawnerType)
            .Select(o => (o.X, o.Y)).ToList() ?? [];
        if (spawners.Count == 0) spawners = [.. GateOffsets.Select(o => (x + o.X, y + o.Y))];
        var altar = new Altar
        {
            X = x, Y = y, Rotation = rotation, Model = model, Components = components, States = 0,
            Gates = [.. spawners.Select(player.Layout.Near)],
            InteractionIndex = (byte)Math.Max(0, components.ToList().IndexOf("InteractionAction")),
            TransitionIndex = (byte)Math.Max(0, components.ToList().IndexOf("Transitionable")),
        };
        Altars.AddOrUpdate(player.Area, altar);
        await CreateAltarObject(player, altar);
        await CreateArenaFixtures(player, altar);
        Keep(player, altar);
        Console.WriteLine($"[bestiary] Blood Altar 0x{altar.Id:x} at ({x}, {y}) {(line is null ? "(fallback cell)" : "(room line)")}");
    }

    const string AltarStateKey = "Bestiary/Altar";

    sealed record KeptAltar(uint Id, uint[] Ids, int X, int Y, float Rotation, string Model, string[] Components,
        int States, byte InteractionIndex, byte TransitionIndex, int[][] Gates, uint[]? FixtureIds = null,
        bool Sealed = false, bool GatesActive = false, bool PresentationActive = false,
        uint Stand = 0, JsonElement? ArenaGates = null);

    static void Keep(Player player, Altar altar) =>
        player.Instance.ContentState[AltarStateKey] = JsonSerializer.Serialize(new KeptAltar(altar.Id, [.. altar.Ids],
            altar.X, altar.Y, altar.Rotation, altar.Model, [.. altar.Components], altar.States, altar.InteractionIndex,
            altar.TransitionIndex, [.. altar.Gates.Select(g => new[] { g.X, g.Y })], [.. altar.FixtureIds], altar.Sealed, altar.GatesActive,
            altar.PresentationActive));

    static IEnumerable<uint> ParseLegacyArenaGates(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Array } arr) yield break;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetUInt32(out uint flatId) && flatId != 0)
                yield return flatId;
            else if (item.ValueKind == JsonValueKind.Array)
            {
                using var e = item.EnumerateArray();
                if (e.MoveNext() && e.Current.ValueKind == JsonValueKind.Number && e.Current.TryGetUInt32(out uint tripleId) && tripleId != 0)
                    yield return tripleId;
            }
        }
    }

    static Altar? Restore(Player player)
    {
        if (!player.Instance.ContentState.TryGetValue(AltarStateKey, out string? text)) return null;
        try
        {
            if (JsonSerializer.Deserialize<KeptAltar>(text) is not { } k) return null;
            byte interactionIndex = k.InteractionIndex;
            byte transitionIndex = k.TransitionIndex;
            if (k.Components is { Length: > 0 } comps)
            {
                int ia = Array.IndexOf(comps, "InteractionAction");
                int tr = Array.IndexOf(comps, "Transitionable");
                if (interactionIndex == 0 && ia > 0) interactionIndex = (byte)ia;
                if (transitionIndex == 0 && tr > 0) transitionIndex = (byte)tr;
            }
            if (interactionIndex == 0 || transitionIndex == 0) return null;
            var fixtureIds = k.FixtureIds is { Length: var len } && len == MenagerieFixtures.Length
                ? [.. k.FixtureIds]
                : new uint[MenagerieFixtures.Length];
            var legacyRetire = new List<uint>();
            bool legacySealedStand = k.Stand != 0;
            if (legacySealedStand) legacyRetire.Add(k.Stand);
            foreach (uint g in ParseLegacyArenaGates(k.ArenaGates))
                if (g != 0 && !fixtureIds.Contains(g) && !legacyRetire.Contains(g)) legacyRetire.Add(g);
            return new Altar
            {
                Id = legacySealedStand ? 0 : k.Id, Ids = [.. k.Ids], X = k.X, Y = k.Y, Rotation = k.Rotation, Model = k.Model,
                Components = k.Components, States = k.States, InteractionIndex = interactionIndex,
                TransitionIndex = transitionIndex, Sealed = k.Sealed, GatesActive = k.GatesActive,
                PresentationActive = k.PresentationActive,
                Gates = [.. k.Gates.Select(g => (g[0], g[1]))], FixtureIds = fixtureIds,
                LegacyRetireIds = legacyRetire,
                NeedsAltarCreate = legacySealedStand || k.Id == 0,
            };
        }
        catch (JsonException) { return null; }
    }

    static async Task CreateAltarObject(Player player, Altar altar)
    {
        uint id = player.TakeObjectId();
        var obj = new QuestObject(altar.X, altar.Y, altar.Components, altar.Rotation, Model: altar.Model, TransitionState: 1)
        {
            Awake = true,
            InteractionFlags = 1,
            // No shared states: MenagerieCraftingBench.ot has an empty StateMachine (server and client). client.db's
            // object_type_shared_states gives its row (10603) MiracleMapDevice1's two states, and the client stops on the
            // count ("Number of shared states is different on client and server").
            StateMachine = new StateMachineData([], 0),
        };
        // Awake = true sets ObjectFlags 0x02 so 0x02bb puts the altar into the wake zone directly (no separate 0x01a9).
        await SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(Type), obj.Blob()),
            $"0x02bb create the Blood Altar 0x{id:x} at ({altar.X}, {altar.Y}) of {player.Layout.Id}");
        await RegisterStationaryCollision(player, id, Type, altar.X, altar.Y, altar.Rotation, editorKey: null, model: altar.Model);
        altar.Id = id;
        altar.Ids.Add(id);
        Keep(player, altar);
    }

    /// <summary>The league quest flag the challenges panel's Bestiary tab needs (EinharIntroduction, 69 in the client's
    /// built-in list): 0x1407f9940 adds the tab (0x1407fa2a0) only when Player +0x1d0 has it.</summary>
    public const int BookFlag = 69;

    /// <summary>GameEvents.PlayerEntered: an account that has met Einhar gets the Bestiary tab; the Menagerie places its
    /// altar and sends the beasts up front (elsewhere the book asks for them, C→S 0x21e).</summary>
    public static async Task Entered(Player player)
    {
        var world = WorldOf(PlayerOf(player));
        if (!player.Character.LeagueQuestFlags.Contains(BookFlag)
            && (player.Character.LeagueQuestFlags.Contains(Quests.League.MenagerieUnlocked) || BestiaryCaptures.Load(world.AccountData).Count > 0))
            await world.SetLeagueQuestFlagsAsync([BookFlag]);
        if (!InMenagerie(player)) return;
        // A kept instance generated before the module (re)loaded has no altar yet.
        await Place(player);
        await Sync(player);
        if (!Altars.TryGetValue(player.Area, out var altar)) return;
        if (altar.Active is { } ritual && Current(ritual.Owner))
        {
            // A ritual is running: the closed gates block the newcomer too.
            ApplyFixtureBlockers(player, altar, active: true);
            await Send(player, InstanceInventories.InventoryPermissions(BestiaryCraftingInventory, notWritable: true, skipScans: true),
                "0x00c2 Blood Altar crafting inventory locked (joiner)");
            return;
        }
        // The crafter left an empty instance mid-ritual (nobody was there to be sent the opening): open it now.
        altar.Active = null;
        await RecoverIdleAltar(player, altar);
    }

    /// <summary>GameEvents.ObjectUse: walk to the altar and open its window.</summary>
    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double at)
    {
        if (AltarFor(player) is not { } altar || !altar.Ids.Contains(use.TargetId)) return false;
        if (!Current(player) || player.PlayerLife == 0) return true;
        if (altar.Active is { } running && Busy(player, running))
        {
            await PlayerOf(player).Tell("The Blood Altar is sealed until the released beasts are slain.");
            return true;
        }
        if (altar.Active is not null) altar.Active = null;
        await RecoverIdleAltar(player, altar);
        var world = WorldOf(PlayerOf(player));
        if (!await world.WalkUpTo(altar.X, altar.Y, player.StationaryInteractionSize(altar.Id), at)) return true;
        // The walk can finish after another player sealed the altar or closed everyone's windows.
        if (player.ModuleWindow != Window) await ClearPreviews(player);
        if (!Current(player) || player.PlayerLife == 0 || altar.Active is not null) return true;
        await Sync(player);
        if (!Current(player) || player.PlayerLife == 0 || altar.Active is not null) return true;
        await world.OpenWindow(Window, InstanceBestiary.AltarUi, "0x007b open the Blood Altar");
        return true;
    }

    // ---- what the client knows ---------------------------------------------------------------------------------------

    /// <summary>A beast as the client lists it: its rare name's words and its mods (only those the data knows: an unknown
    /// hash is an error on the client).</summary>
    static InstanceBestiary.Beast Wire(Player player, BestiaryCaptures.Beast b)
    {
        var mods = ItemsFor(player).Mods;
        return new(BestiaryCaptures.WireId(b.Id), BestiaryRecipes.VarietyHash(b.Variety), b.Level, (byte)b.Rarity,
            [.. b.NameWords.Take(3)],
            [.. b.Mods.Where(m => mods.ByHash(m.Hash) is not null).Select(m => (m.Hash, (IReadOnlyList<int>)m.Values))]);
    }

    /// <summary>New captures reach a client that already has its list (the list appends, with the client's own
    /// "New Beast Captured" notice); one without it gets them with the whole list when it asks.</summary>
    public static Task Captured(Player player, IReadOnlyList<BestiaryCaptures.Beast> beasts) =>
        Captured(player, beasts, []);

    /// <summary>Compatibility overload for callers compiled before species-progress refreshes.</summary>
    public static Task Captured(Player player, IReadOnlyList<BestiaryCaptures.Beast> beasts,
        IReadOnlyList<BestiaryCaptures.Beast> evicted) =>
        Captured(player, beasts, evicted, refreshSpecies: false);

    /// <summary>Pushes newly captured/restored beasts (and 0x21c removals for any evicted at capacity) to a client,
    /// initializing an unsynced client with 0x220 progress and its prior 0x21b list first (retail full-list-then-append
    /// sequence so the client's non-empty session list displays the "New Beast Captured" notice) and refreshing
    /// species/recipe progress when <paramref name="refreshSpecies"/> is true.</summary>
    public static async Task Captured(Player player, IReadOnlyList<BestiaryCaptures.Beast> beasts,
        IReadOnlyList<BestiaryCaptures.Beast> evicted, bool refreshSpecies)
    {
        if (unloaded || player.Closed) return;
        int gen = Volatile.Read(ref syncGeneration);
        var gate = SyncGateFor(player);
        await gate.WaitAsync();
        try
        {
            if (!IsSyncGeneration(gen) || player.Closed) return;
            bool synced = IsSynced(player);
            var sentBeasts = LoadSentBeasts(player);
            if (evicted.Count > 0)
            {
                var toRemove = evicted.Where(b => synced || sentBeasts.Contains(b.Id)).ToList();
                if (toRemove.Count > 0 && Current(player))
                {
                    var wireIds = toRemove.Select(b => BestiaryCaptures.WireId(b.Id)).ToList();
                    await Send(player, InstanceBestiary.RemoveBeasts(wireIds),
                        $"0x021c {toRemove.Count} oldest beast(s) evicted at capacity");
                    if (!IsSyncGeneration(gen)) return;
                    bool changed = false;
                    foreach (var b in toRemove) changed |= sentBeasts.Remove(b.Id);
                    if (changed) SaveSentBeasts(player, sentBeasts);
                }
                if (!IsSyncGeneration(gen) || !Current(player)) return;
                await PlayerOf(player).Tell(BestiaryTables.CapacityNotice);
                if (!IsSyncGeneration(gen) || !Current(player)) return;
            }
            if (beasts.Count == 0 || !Current(player)) return;
            var stored = BestiaryCaptures.Load(WorldOf(PlayerOf(player)).AccountData);
            var storedIds = stored.Select(b => b.Id).ToHashSet();
            var toSend = beasts.Where(b => storedIds.Contains(b.Id) && !sentBeasts.Contains(b.Id)).ToList();
            if (synced && toSend.Count == 0) return;
            bool sentAdd = false;
            if (!synced)
            {
                var addedIds = beasts.Select(b => b.Id).ToHashSet();
                var prior = stored
                    .Where(b => !addedIds.Contains(b.Id) && !sentBeasts.Contains(b.Id))
                    .ToList();
                BestiaryCaptures.RememberSpecies(player, prior);
                await SendProgress(player);
                if (!IsSyncGeneration(gen) || !Current(player)) return;
                if (prior.Count > 0)
                {
                    await Send(player, InstanceBestiary.Beasts([.. prior.Select(b => Wire(player, b))]),
                        $"0x021b captured beasts: {prior.Count}");
                    if (IsSyncGeneration(gen) && player.Connection.PlayerSent && !player.Closed)
                    {
                        foreach (var b in prior) sentBeasts.Add(b.Id);
                        SaveSentBeasts(player, sentBeasts);
                        sentAdd = true;
                    }
                    if (!IsSyncGeneration(gen) || !Current(player)) return;
                }
            }
            else if (refreshSpecies)
            {
                await SendProgress(player);
                if (!IsSyncGeneration(gen) || !Current(player)) return;
            }
            if (toSend.Count > 0)
            {
                await Send(player, InstanceBestiary.Beasts([.. toSend.Select(b => Wire(player, b))]),
                    $"0x021b {toSend.Count} new captured beast(s)");
                if (IsSyncGeneration(gen) && player.Connection.PlayerSent && !player.Closed)
                {
                    foreach (var b in toSend) sentBeasts.Add(b.Id);
                    SaveSentBeasts(player, sentBeasts);
                    sentAdd = true;
                }
            }
            if (!synced && sentAdd && IsSyncGeneration(gen) && Current(player)) MarkSynced(player);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>C→S 0x222: the Bestiary book's Release Beast.</summary>
    public static async Task Release(IModuleContext module, Player player, ushort wireId)
    {
        if (!Current(player) || player.PlayerLife == 0) return;
        var account = WorldOf(PlayerOf(player)).AccountData;
        if (BestiaryCaptures.Load(account).FirstOrDefault(b => BestiaryCaptures.WireId(b.Id) == wireId) is not { } beast
            || !BestiaryCaptures.Consume(account, [beast.Id]))
        {
            module.Log($"{PlayerOf(player).Character} <= 0x0222 release beast {wireId}: not stored");
            return;
        }
        await SendRemovedSynced(player, [beast.Id], $"0x021c released beast {wireId} (variety {beast.Variety})");
    }

    /// <summary>The beasts and unlocked recipes, once per instance connection (also C→S 0x21e).</summary>
    public static async Task Sync(Player player)
    {
        if (unloaded || player.Closed) return;
        int gen = Volatile.Read(ref syncGeneration);
        var gate = SyncGateFor(player);
        await gate.WaitAsync();
        try
        {
            if (!IsSyncGeneration(gen) || !Current(player) || IsSynced(player)) return;
            var beasts = BestiaryCaptures.Load(WorldOf(PlayerOf(player)).AccountData);
            BestiaryCaptures.RememberSpecies(player, beasts);
            await SendProgress(player);
            if (!IsSyncGeneration(gen) || !Current(player)) return;
            var sentBeasts = LoadSentBeasts(player);
            var toSend = beasts.Where(b => !sentBeasts.Contains(b.Id)).ToList();
            if (toSend.Count > 0 || beasts.Count == 0)
            {
                await Send(player, InstanceBestiary.Beasts([.. toSend.Select(b => Wire(player, b))]),
                    $"0x021b captured beasts: {toSend.Count}");
                if (IsSyncGeneration(gen) && player.Connection.PlayerSent && !player.Closed)
                {
                    bool changed = false;
                    foreach (var b in toSend) changed |= sentBeasts.Add(b.Id);
                    if (changed) SaveSentBeasts(player, sentBeasts);
                }
            }
            if (IsSyncGeneration(gen) && Current(player)) MarkSynced(player);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Sends <c>S→C 0x0220</c> Bestiary progress serialized with <see cref="Captured"/> and <see cref="Sync"/>
    /// so a map-entry refresh cannot interleave or overwrite a newer species bitfield.</summary>
    internal static async Task SendProgressSynced(Player player)
    {
        if (unloaded || player.Closed) return;
        int gen = Volatile.Read(ref syncGeneration);
        var gate = SyncGateFor(player);
        await gate.WaitAsync();
        try
        {
            if (!IsSyncGeneration(gen) || !Current(player)) return;
            await SendProgress(player);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Sends <c>S→C 0x021c</c> removals serialized with <see cref="Captured"/> and <see cref="Sync"/>
    /// so a removal cannot overtake an in-flight <c>0x021b</c> snapshot and leave ghost beasts on the client.</summary>
    internal static async Task SendRemovedSynced(Player player, IReadOnlyList<ulong> ids, string log,
        bool swallowErrors = false)
    {
        if (ids.Count == 0 || unloaded || player.Closed) return;
        int gen = Volatile.Read(ref syncGeneration);
        var gate = SyncGateFor(player);
        await gate.WaitAsync();
        try
        {
            if (!IsSyncGeneration(gen) || !Current(player)) return;
            var packet = InstanceBestiary.RemoveBeasts([.. ids.Select(BestiaryCaptures.WireId)]);
            bool sent;
            if (swallowErrors) sent = await TrySend(player, packet, log);
            else { await Send(player, packet, log); sent = true; }
            if (!sent || !IsSyncGeneration(gen)) return;
            var sentBeasts = LoadSentBeasts(player);
            bool changed = false;
            foreach (ulong id in ids) changed |= sentBeasts.Remove(id);
            if (changed) SaveSentBeasts(player, sentBeasts);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>GameEvents.TransferFailed: reconciles stored beasts against <see cref="SentBeastsKey"/> so removals
    /// (including partially sent lists before <see cref="MarkSynced"/>) and, when already synced, missed additions
    /// reach the client after a refused transfer.</summary>
    internal static async Task ReconcileSynced(Player player)
    {
        if (unloaded || player.Closed) return;
        int gen = Volatile.Read(ref syncGeneration);
        var gate = SyncGateFor(player);
        await gate.WaitAsync();
        try
        {
            if (!IsSyncGeneration(gen) || !Current(player)) return;
            bool synced = IsSynced(player);
            bool tracked = IsSyncedTracked(player);
            var sentBeasts = LoadSentBeasts(player);
            if (!synced && sentBeasts.Count == 0) return;
            var stored = BestiaryCaptures.Load(WorldOf(PlayerOf(player)).AccountData);
            var storedIds = stored.Select(b => b.Id).ToHashSet();
            var removed = sentBeasts.Where(id => !storedIds.Contains(id)).ToList();
            List<BestiaryCaptures.Beast> missing = tracked ? [.. stored.Where(b => !sentBeasts.Contains(b.Id))] : [];
            if (removed.Count == 0 && missing.Count == 0) return;
            if (removed.Count > 0)
            {
                await Send(player, InstanceBestiary.RemoveBeasts([.. removed.Select(BestiaryCaptures.WireId)]),
                    $"0x021c {removed.Count} beast(s) removed (transfer-failed reconcile)");
                if (!IsSyncGeneration(gen)) return;
                foreach (ulong id in removed) sentBeasts.Remove(id);
                SaveSentBeasts(player, sentBeasts);
            }
            if (missing.Count > 0)
            {
                if (!IsSyncGeneration(gen) || !Current(player)) return;
                BestiaryCaptures.RememberSpecies(player, missing);
                await SendProgress(player);
                if (!IsSyncGeneration(gen) || !Current(player)) return;
                await Send(player, InstanceBestiary.Beasts([.. missing.Select(b => Wire(player, b))]),
                    $"0x021b {missing.Count} beast(s) added (transfer-failed reconcile)");
                if (IsSyncGeneration(gen) && player.Connection.PlayerSent && !player.Closed)
                {
                    foreach (var b in missing) sentBeasts.Add(b.Id);
                    SaveSentBeasts(player, sentBeasts);
                }
            }
        }
        catch (Exception ex) when (IsOutputFailure(player, ex)) { }
        finally
        {
            gate.Release();
        }
    }

    static Task SendProgress(Player player)
    {
        var species = BestiaryCaptures.Species(player);
        var recipes = BestiaryRecipes.All
            .Where(r => Offered(player, r) && BestiaryRecipes.UnlockedBySpecies(r, species))
            .Select(r => r.Row).ToList();
        return Send(player, InstanceBestiary.Progress(species, recipes),
            $"0x0220 Bestiary progress: {recipes.Count} recipes unlocked");
    }

    /// <summary>Clears any Blood Altar preview monsters for <paramref name="player"/> when their altar window is no longer open.</summary>
    public static Task CleanupClosedWindowPreviews(Player player) =>
        InMenagerie(player) && player.ModuleWindow != Window && Previews.TryGetValue(player, out var selection)
            ? ClearPreviews(player, selection) : Task.CompletedTask;

    // The selected wire IDs and their actors have the same lifetime. Replace both before awaiting
    // any removal, so an older request cannot overwrite a newer selection or a window close.
    static Task ClearPreviews(Player player, Selection? expected = null) => ReplaceSelection(player, null, expected);

    static async Task ReplaceSelection(Player player, Selection? next, Selection? expected = null)
    {
        uint[] snapshot;
        lock (PreviewsLock)
        {
            Previews.TryGetValue(player, out var old);
            if (expected is not null && !ReferenceEquals(old, expected)) return;
            snapshot = old is null ? [] : [.. old.Actors];
            if (next is null) Previews.Remove(player);
            else Previews.AddOrUpdate(player, next);
        }
        foreach (uint id in snapshot)
            await RemoveMonster(player, id, "Blood Altar preview cleared");
    }

    static async Task ShowPreviews(Player player, Altar altar, Selection selection, IReadOnlyList<BestiaryCaptures.Beast> preview)
    {
        bool Owned() => Previews.TryGetValue(player, out var current) && ReferenceEquals(current, selection);
        var world = WorldOf(PlayerOf(player));
        for (int i = 0; i < preview.Count; i++)
        {
            if (!Owned()) return;
            if (SlotClosed(player) is not null)
            {
                await ClearPreviews(player, selection);
                return;
            }
            var beast = preview[i];
            (int X, int Y) gate = altar.Gates.Count > 0 ? altar.Gates[i % altar.Gates.Count] : (altar.X + 20, altar.Y);
            float facing = (float)Math.Atan2(altar.Y - gate.Y, altar.X - gate.X);
            var rarity = Monsters.Find(beast.Variety.ToString())?.Id.Contains("SpiritBoss", StringComparison.Ordinal) == true
                ? MonsterRarity.Unique : beast.Rarity;
            if (await world.SpawnMonsterAsync(beast.Variety.ToString(), gate.X, gate.Y,
                    new MonsterSpawnOptions(Level: beast.Level, Rarity: rarity, Rotation: facing, Friendly: true, NonBlocking: true)) is uint id)
            {
                bool tracked;
                lock (PreviewsLock)
                {
                    tracked = Owned();
                    if (tracked) selection.Actors.Add(id);
                }
                if (!tracked)
                {
                    await RemoveMonster(player, id, "Blood Altar preview superseded during spawn");
                    return;
                }
            }
            if (SlotClosed(player) is not null)
            {
                await ClearPreviews(player, selection);
                return;
            }
        }
    }

    /// <summary>C→S 0x021f: stores per-player manual beast wire ID overrides for the Blood Altar, or clears them on count 0.</summary>
    public static void SetManualBeasts(IModuleContext module, Player player, ReadOnlySpan<byte> bytes) =>
        _ = SetManualBeastsAsync(module, player, bytes.ToArray());

    /// <summary>C→S 0x021f: stores per-player manual beast wire ID overrides for the Blood Altar, or clears them on count 0,
    /// and preview-spawns the selected beasts behind the spawner gates.</summary>
    public static async Task SetManualBeastsAsync(IModuleContext module, Player player, byte[] bytes)
    {
        if (!InMenagerie(player) || SlotClosed(player) is not null || bytes.Length < 3) return;
        int count = bytes[2];
        if (count > BestiaryRecipes.BeastsPerRecipe || bytes.Length < 3 + count * 2) return;
        var selected = new ushort[count];
        for (int i = 0; i < count; i++)
            selected[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(3 + i * 2, 2));
        var selection = count == 0 ? null : new Selection(selected);
        await ReplaceSelection(player, selection);
        if (selection is null || !Previews.TryGetValue(player, out var current) || current != selection) return;
        if (SlotClosed(player) is not null)
        {
            await ClearPreviews(player, selection);
            return;
        }
        module.Log($"{PlayerOf(player).Character} <= 0x021f Blood Altar manual beasts: [{string.Join(", ", selected)}]");
        var stored = BestiaryCaptures.Load(WorldOf(PlayerOf(player)).AccountData);
        var chosen = selected.Select(id => stored.FirstOrDefault(b => BestiaryCaptures.WireId(b.Id) == id))
            .OfType<BestiaryCaptures.Beast>().ToList();
        if (chosen.Count > 0 && AltarFor(player) is { } altar) await ShowPreviews(player, altar, selection, chosen);
    }

    /// <summary>C→S 0x00ef: Ctrl+click quick-move out of (intoAltar=0) or into (intoAltar=1) <c>BestiaryCrafting</c> row 31.</summary>
    public static async Task QuickMove(IModuleContext module, Player player, byte[] bytes)
    {
        if (bytes.Length < QuickMoveLength || !Current(player) || player.PlayerLife == 0) return;
        uint itemId = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2, 4));
        bool intoAltar = bytes[7] != 0;
        if (SlotClosed(player) is { } why)
        {
            module.Log($"{PlayerOf(player).Character} <= 0x00ef Blood Altar quick-move item {itemId} (into={intoAltar}): refused ({why})");
            return;
        }

        var items = ItemsOf(player);
        bool expandedAllowed = ExpandedInventoryGranted(player);
        if (!intoAltar)
        {
            byte[] destRows = expandedAllowed
                ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory]
                : [PlayerInventories.MainInventory];
            byte placedRow = 0;
            List<uint> invRemoved = [];
            List<InventoryItem> invAdded = [];
            bool found = false, placed = false;
            var prefetched = items.Items(Slot).FirstOrDefault(i => i.Id == itemId);
            (int Limit, int FullLimit)? prefetchLimits = prefetched is null ? null : PlayerInventories.ResolveStackLimits(prefetched.Item, ShapeOf);
            Saves.Atomically(() =>
            {
                var entry = items.Items(Slot).FirstOrDefault(i => i.Id == itemId);
                if (entry is null || items.IsOffered(entry.Id)) return;
                if (prefetched is null || prefetchLimits is not { } entryLimits
                    || entry.Item.TypeHash != prefetched.Item.TypeHash
                    || entry.Item.Components.Contains("Stack") != prefetched.Item.Components.Contains("Stack")) return;
                found = true;
                foreach (byte row in destRows)
                {
                    if (!items.Fits(row, entry.Item, ShapeOf, entryLimits)) continue;
                    if (items.Remove(Slot, entry.Id) != entry)
                        throw new InvalidOperationException("Blood Altar item changed during transfer");
                    var stacked = items.AddStacked(row, entry.Item, ShapeOf, entryLimits);
                    if (stacked.Left != 0) throw new InvalidOperationException("Blood Altar item no longer fits");
                    invRemoved.AddRange(stacked.RemovedIds);
                    invAdded.AddRange(stacked.AddedItems);
                    placedRow = row;
                    placed = true;
                    break;
                }
            });
            if (!found) return;
            if (!placed)
            {
                await Send(player, InstanceItems.InventoryFull(), "0x0117 Blood Altar Ctrl+click take: inventory full");
                return;
            }
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(placedRow),
                items.NextRevision(placedRow), invRemoved, invAdded),
                $"0x00bf Blood Altar Ctrl+click took item {itemId} -> row {placedRow}");
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(Slot),
                items.NextRevision(Slot), [itemId], []),
                $"0x00bf Blood Altar Ctrl+click removed item {itemId} from row {Slot}");
            return;
        }

        // Allow pulling out of ExpandedInventory in recovery mode (mode 2: occupied without active grant) while keeping deposits gated on grant.
        bool expandedReadable = expandedAllowed || items.Items(PlayerInventories.ExpandedInventory).Count > 0;
        byte[] srcRows = expandedReadable
            ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory]
            : [PlayerInventories.MainInventory];
        byte movedFrom = 0;
        InventoryItem? placedInAltar = null;
        Saves.Atomically(() =>
        {
            if (items.Items(Slot).Count > 0) return;
            foreach (byte row in srcRows)
            {
                var entry = items.Items(row).FirstOrDefault(i => i.Id == itemId);
                if (entry is null || items.IsOffered(entry.Id)) continue;
                if (entry.Item.Components.Contains("Quest") || ItemsFor(player).Stash.IsQuestItem(entry.Item.TypeHash)
                    || entry.Item.MercenaryLocked || entry.Item.SkinTransferSource is not null
                    || GameEvents.FirstInventoryRefusal(player, Slot, entry.Item, null, 0, 0) is not null)
                    return;
                var shape = ShapeOf(entry.Item);
                if (shape is { Width: > 2 } or { Height: > 4 }) return;
                items.Remove(row, entry.Id);
                placedInAltar = items.Add(Slot, 0, 0, entry.Item);
                movedFrom = row;
                return;
            }
        });
        if (placedInAltar is null) return;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(Slot),
            items.NextRevision(Slot), [], [placedInAltar]),
            $"0x00bf Blood Altar Ctrl+click placed item {placedInAltar.Id} into row {Slot}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(movedFrom),
            items.NextRevision(movedFrom), [itemId], []),
            $"0x00bf Blood Altar Ctrl+click removed item {itemId} from row {movedFrom}");
        if (movedFrom == PlayerInventories.ExpandedInventory)
            await SyncExpandedInventory(player);
        await GameEvents.RunInventoryChanged(player, movedFrom);
        await GameEvents.RunInventoryChanged(player, Slot);
    }

    // ---- crafting ----------------------------------------------------------------------------------------------------

    /// <summary>C→S 0x21d: the altar's craft button on a BestiaryRecipes row.</summary>
    public static async Task Craft(IModuleContext module, Player player, ushort row)
    {
        if (!Current(player) || player.PlayerLife == 0) return;
        var modPlayer = PlayerOf(player);
        var world = WorldOf(modPlayer);
        if (world.OpenWindowOwner != Window || AltarFor(player) is not { } altar)
        {
            module.Log($"{modPlayer.Character} <= 0x021d recipe {row} refused: the Blood Altar is not open");
            return;
        }
        if (altar.Active is { } running && Busy(player, running))
        {
            await modPlayer.Tell("The Blood Altar is already in use: slay the released beasts first.");
            return;
        }
        if (altar.Active is not null) altar.Active = null;
        await RecoverIdleAltar(player, altar);
        if (player.PlayerLife == 0 || SlotClosed(player) is not null) return;
        bool hard = LeagueFor(player).HardMode;
        if (BestiaryRecipes.Row(row) is not { } recipe || !Offered(player, recipe))
        {
            await modPlayer.Tell("Invalid crafting option.");
            return;
        }
        var account = world.AccountData;
        var beasts = BestiaryCaptures.Load(account);
        ushort[]? preferred = Previews.TryGetValue(player, out var selection) ? selection.WireIds : null;
        if (BestiaryRecipes.Pick(recipe, beasts, preferred) is not { } picked)
        {
            module.Log($"{modPlayer.Character} recipe {recipe.Id} refused: beasts missing");
            await modPlayer.Tell(BestiaryRecipes.Missing(recipe, beasts));
            return;
        }

        var items = ItemsOf(player);
        var slot = items.Items(Slot) is [var only] ? only : items.Items(Slot).FirstOrDefault();
        var ctx = new BestiaryOutcomes.Context(ItemsFor(player), RollsFor(player), UniquesFor(player), DropsFor(player),
            AreaRng(player), picked[0].Level, hard);
        var result = BestiaryOutcomes.Craft(recipe, slot?.Item, ctx);
        if (result.Refusal is { } why)
        {
            module.Log($"{modPlayer.Character} recipe {recipe.Id} refused: {why}");
            if (slot is not null && result.WrongBaseType)
                await modPlayer.Send(InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.ClientString, 1265 + 1),
                    "0x0018 Blood Altar ItemErrorWrongBaseType (ClientStrings row 1265, wire id 1266)");
            else
                await modPlayer.Tell(why);
            return;
        }
        await StartRitual(module, player, altar, recipe, picked);
    }

    /// <summary>After the last released beast dies: the recipe resolves on the altar's item as it is now (the player may have
    /// changed it meanwhile; a refusal then spends nothing further).</summary>
    static async Task Finish(IModuleContext module, Player player, Altar altar, BestiaryRecipes.Recipe recipe,
        IReadOnlyList<BestiaryCaptures.Beast> picked, IReadOnlySet<ulong> spared, Guid ritualId)
    {
        var modPlayer = PlayerOf(player);
        var world = WorldOf(modPlayer);
        var account = world.AccountData;
        var items = ItemsOf(player);
        var slot = items.Items(Slot) is [var only] ? only : items.Items(Slot).FirstOrDefault();
        var ctx = new BestiaryOutcomes.Context(ItemsFor(player), RollsFor(player), UniquesFor(player), DropsFor(player),
            AreaRng(player), picked[0].Level, LeagueFor(player).HardMode);
        var result = BestiaryOutcomes.Craft(recipe, slot?.Item, ctx);
        if (result.Refusal is { } why)
        {
            await RefundReservedBeasts(player, account, ritualId);
            module.Log($"{modPlayer.Character} recipe {recipe.Id} refused at the end of the ritual: {why}");
            await modPlayer.Tell(why);
            return;
        }

        var made = result.Made;
        bool portalOnly = result.PortalArea is not null && made.Count == 0
            && (slot is null || ReferenceEquals(result.Kept, slot.Item));
        if (portalOnly)
        {
            if (!BestiaryCaptures.HasReservation(account, ritualId))
            {
                await modPlayer.Tell("The beasts for this recipe are no longer in your Menagerie.");
                return;
            }
            uint? openedPortal;
            try { openedPortal = await OpenPortal(player, altar, result.PortalArea!, recipe); }
            catch
            {
                await RefundReservedBeasts(player, account, ritualId);
                throw;
            }
            if (openedPortal is not uint portalId)
            {
                await RefundReservedBeasts(player, account, ritualId);
                return;
            }
            bool cleared;
            try { cleared = BestiaryCaptures.ClearReservation(account, ritualId); }
            catch
            {
                try { await global::Game.RemoveCustomPortal(player, portalId); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
                try { await RefundReservedBeasts(player, account, ritualId); }
                catch { }
                throw;
            }
            if (!cleared)
            {
                await global::Game.RemoveCustomPortal(player, portalId);
                await modPlayer.Tell("The beasts for this recipe are no longer in your Menagerie.");
                return;
            }
            if (!player.Character.LeagueQuestFlags.Contains(Quests.League.EinharUsedBloodAltar))
                await world.SetLeagueQuestFlagsAsync([Quests.League.EinharUsedBloodAltar]);
            module.Log($"{modPlayer.Character} crafted {recipe.Id} ({recipe.Text}) with beasts [{string.Join(", ", picked.Select(b => $"{b.Variety}@{b.Level}"))}] (portal {result.PortalArea})");
            return;
        }

        var (committed, commitRefusal) = Saves.Atomically<(Commit?, string?)>(() =>
        {
            // Validate the slot item before mutating so a moved/offered item never throws and rolls back caches/lifetimes.
            if (slot is not null)
            {
                var current = items.Items(Slot).FirstOrDefault(i => i.Id == slot.Id);
                if (current is null || !ReferenceEquals(current.Item, slot.Item) || items.IsOffered(slot.Id))
                    return (null, "The item in the Blood Altar moved before the craft completed.");
            }
            // Settle the reservation inside the same SQLite transaction as the inventory mutation so an interruption
            // can never leave both the crafted item and an orphaned reservation that refunds on reload.
            if (!BestiaryCaptures.ClearReservation(account, ritualId))
                return (null, "The beasts for this recipe are no longer in your Menagerie.");
            InventoryItem? changed = null, placed = null;
            bool removed = false;
            if (slot is not null)
            {
                if (result.Kept is null)
                {
                    items.Remove(Slot, slot.Id);
                    removed = true;
                }
                else if (!ReferenceEquals(result.Kept, slot.Item))
                    changed = items.Change(Slot, slot.Id, _ => result.Kept);
            }
            var ground = new List<Item>();
            foreach (var item in made)
            {
                // The altar holds one item: the result goes in only when the slot is empty now.
                if (placed is null && items.Items(Slot).Count == 0) placed = items.Add(Slot, 0, 0, item);
                else ground.Add(item);
            }
            return (new Commit(changed, removed, placed, ground), null);
        });
        if (committed is null)
        {
            await RefundReservedBeasts(player, account, ritualId);
            await modPlayer.Tell(commitRefusal ?? "The beasts for this recipe are no longer in your Menagerie.");
            return;
        }

        uint inventory = PlayerInventories.InventoryId(Slot);
        if (committed.Removed && slot is not null)
            await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(Slot), [slot.Id], []),
                $"Blood Altar {recipe.Id}: consumed altar item {slot.Id}");
        if (committed.Changed is { } crafted)
        {
            // Out and back in, so the panel watching the slot sees the item replaced.
            await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(Slot), [crafted.Id], []),
                $"Blood Altar {recipe.Id}: remove crafted item {crafted.Id}");
            await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(Slot), [], [crafted]),
                $"Blood Altar {recipe.Id}: crafted item {crafted.Id}");
        }
        if (committed.Placed is { } placedItem)
            await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(Slot), [], [placedItem]),
                $"Blood Altar {recipe.Id}: made item {placedItem.Id} in the altar");
        int n = 0;
        foreach (var item in committed.Ground)
            await DropBeside(player, altar, item, n++, $"Blood Altar {recipe.Id}");
        if (result.PortalArea is { } area)
            await OpenPortal(player, altar, area, recipe);
        if (!player.Character.LeagueQuestFlags.Contains(Quests.League.EinharUsedBloodAltar))
            await world.SetLeagueQuestFlagsAsync([Quests.League.EinharUsedBloodAltar]);
        module.Log($"{modPlayer.Character} crafted {recipe.Id} ({recipe.Text}) with beasts [{string.Join(", ", picked.Select(b => $"{b.Variety}@{b.Level}"))}]"
            + $"{(committed.Ground.Count > 0 ? $", {committed.Ground.Count} item(s) on the ground" : "")}");
    }

    // ---- the altar's item slot (BestiaryCrafting, row 31) ----------------------------------------------------------------

    /// <summary>The altar's slot is the player's own only while its window is open and no ritual holds the altar.</summary>
    public static string? SlotClosed(Player player)
    {
        if (!Current(player) || player.ModuleWindow != Window) return "the Blood Altar is not open";
        if (AltarFor(player) is { Active: { } ritual } && Busy(player, ritual))
            return "the Blood Altar is sealed during its ritual";
        return null;
    }

    /// <summary>GameEvents.InventoryPick: no item leaves the altar's slot unless its window is open and no ritual runs.</summary>
    public static bool RefusedPick(IModuleContext module, Player player, InstanceItems.PickUpItem pick)
    {
        if (PlayerInventories.Row(pick.InventoryId) != Slot || SlotClosed(player) is not { } why) return false;
        module.Log($"{PlayerOf(player).Character} <= 0x0028 pick item {pick.ItemId} from the Blood Altar: refused ({why})");
        return true;
    }

    /// <summary>GameEvents.InventoryPlace: no item enters the altar's slot unless its window is open and no ritual runs.</summary>
    public static bool RefusedPlace(IModuleContext module, Player player, InstanceItems.PlaceItem place)
    {
        if (PlayerInventories.Row(place.InventoryId) != Slot || SlotClosed(player) is not { } why) return false;
        module.Log($"{PlayerOf(player).Character} <= 0x002a place into the Blood Altar: refused ({why})");
        return true;
    }

    /// <summary>GameEvents.InventoryItemAction: no held item merges onto or swaps in the altar's slot while closed or busy.</summary>
    public static bool RefusedItemAction(IModuleContext module, Player player, InstanceItems.ItemAction action)
    {
        if (PlayerInventories.Row(action.InventoryId) != Slot || SlotClosed(player) is not { } why) return false;
        module.Log($"{PlayerOf(player).Character} <= 0x004a action on item {action.ItemId} in the Blood Altar: refused ({why})");
        return true;
    }

    /// <summary>GameEvents.InventoryPlacementRefusal: the slot is a 2 × 4 grid on the client but holds one item; a placement
    /// that displaces it is a swap, any other one while it is full is refused.</summary>
    public static string? PlacementRefusal(InventoryPlacement placement)
    {
        if (placement.Row != Slot) return null;
        if (SlotClosed(placement.Player) is { } why) return why;
        return ItemsOf(placement.Player).Items(Slot).Any(i => i.Id != placement.Replaced?.Id) ? "the Blood Altar holds one item" : null;
    }

    // ---- the ritual: the beasts leave the gates, fight, and their blood feeds the altar ----------------------------------

    static bool OutputEnded(Player p) =>
        p.Closed || p.LeavingArea || p.Connection.WorldOutput.Closed || p.Connection.Ended.Task.IsCompleted;

    static bool IsOutputFailure(Player p, Exception error) =>
        error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || OutputEnded(p) && error is OperationCanceledException or InvalidOperationException;

    static async Task<bool> TrySend(Player client, byte[] bytes, string log)
    {
        try
        {
            await Send(client, bytes, log);
            return true;
        }
        catch (Exception ex) when (IsOutputFailure(client, ex))
        {
            return false;
        }
    }

    static async Task SendShared(Player player, IReadOnlyList<Player> clients, byte[] bytes, string log)
    {
        bool framed = false;
        foreach (var c in clients)
        {
            if (!Current(c) || !ReferenceEquals(c.Instance, player.Instance)) continue;
            if (c.Area.Owned && c.Connection.WorldOutput.Started)
            {
                if (!framed)
                {
                    framed = true;
                    await TrySend(c, bytes, log);
                }
            }
            else
            {
                await TrySend(c, (byte[])bytes.Clone(), log);
            }
        }
        if (!framed && clients.Count == 0 && Current(player) && player.Connection.WorldOutput.Started)
            await TrySend(player, bytes, log);
    }

    static async Task SendEach(IReadOnlyList<Player> clients, byte[] bytes, string log)
    {
        for (int i = 0; i < clients.Count; i++)
            await TrySend(clients[i], (byte[])bytes.Clone(), i == 0 ? log : "");
    }

    static async Task RefundReservedBeasts(Player player, ISavedData account, Guid ritualId)
    {
        var restored = BestiaryCaptures.RefundReservation(account, ritualId);
        if (restored.Count > 0 && !player.Closed)
            await Captured(player, restored);
    }

    static async Task RefundPersistedReservation(Player player)
    {
        var account = WorldOf(PlayerOf(player)).AccountData;
        var restored = BestiaryCaptures.RefundAllReservations(account);
        if (restored.Count > 0 && !player.Closed)
            await Captured(player, restored);
    }

    static async Task AbortSpawn(Player player, Altar altar, Ritual ritual)
    {
        ritual.Spawning = false;
        if (ReferenceEquals(altar.Active, ritual)) altar.Active = null;
        try
        {
            var carrier = Clients(player).FirstOrDefault();
            foreach (uint actorId in ritual.Alive.ToArray())
            {
                if (carrier is not null) await RemoveMonster(carrier, actorId, "ritual aborted during spawn");
                else
                {
                    if (player.Area.Monsters.Remove(actorId, out var m)) { m.Dead = true; m.Life = 0; ++m.ActionGeneration; }
                    player.Area.DormantRoster.Remove(actorId);
                    player.Instance?.World.MonsterOrigins.TryRemove(actorId, out _);
                }
            }
            ritual.Alive.Clear();
            if (carrier is not null) await RemoveRitualDaemons(carrier, ritual);
            else
            {
                foreach (uint daemonId in ritual.Daemons)
                {
                    if (player.Area.Monsters.Remove(daemonId, out var m)) { m.Dead = true; m.Life = 0; ++m.ActionGeneration; }
                    player.Area.DormantRoster.Remove(daemonId);
                    player.Instance?.World.MonsterOrigins.TryRemove(daemonId, out _);
                }
                ritual.Daemons.Clear();
            }
            if (carrier is not null)
            {
                await SetSealed(carrier, altar, false);
                await SetArenaGates(carrier, altar, closed: false);
                await EndRitualPresentation(carrier, altar);
                await ClearHub(carrier);
            }
            else
            {
                // Keep Sealed/GatesActive true so the next entrant's RecoverIdleAltar publishes the unseal/open
                // records into AreaObjectRecords instead of replaying closed gates.
                if (player.Instance is not null) Keep(player, altar);
                await EndRitualPresentation(player, altar, departing: player);
            }
        }
        finally
        {
            try { await RefundReservedBeasts(player, WorldOf(PlayerOf(player)).AccountData, ritual.Id); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    static async Task StartRitual(IModuleContext module, Player player, Altar altar, BestiaryRecipes.Recipe recipe,
        IReadOnlyList<BestiaryCaptures.Beast> picked)
    {
        if (!Current(player) || player.PlayerLife == 0) return;
        var modPlayer = PlayerOf(player);
        var world = WorldOf(modPlayer);
        var account = world.AccountData;
        var ids = picked.Select(b => b.Id).ToList();
        var spared = new HashSet<ulong>();
        foreach (var beast in picked.Where(b => b.Red))
            foreach (var mod in beast.Mods)
                if (ItemsFor(player).Mods.ByHash(mod.Hash) is { Stats: [var stat] }
                    && stat.Id == Stat.BeastPctChanceToNotBeConsumed && mod.Values is [var chance]
                    && AreaRng(player).Next(100) < chance)
                {
                    spared.Add(beast.Id);
                    break;
                }
        var ritual = new Ritual(module, player, recipe, picked, spared);
        bool busy = false;
        lock (altar)
        {
            if (altar.Active is { } running)
            {
                if (Busy(player, running)) busy = true;
                else altar.Active = null;
            }
            if (!busy) altar.Active = ritual;
        }
        if (busy)
        {
            await modPlayer.Tell("The Blood Altar is already in use: slay the released beasts first.");
            return;
        }
        int spawned = 0;
        try
        {
            await ClearPreviews(player);
            if (!ReferenceEquals(altar.Active, ritual) || !Current(player) || player.PlayerLife == 0
                || player.ModuleWindow != Window)
            {
                if (ReferenceEquals(altar.Active, ritual)) altar.Active = null;
                return;
            }
            if (!BestiaryCaptures.ReserveConsume(account, ritual.Id, ids, spared))
            {
                ritual.Spawning = false;
                if (ReferenceEquals(altar.Active, ritual)) altar.Active = null;
                await modPlayer.Tell("The beasts for this recipe are no longer in your Menagerie.");
                return;
            }
            var consumedIds = ids.Where(id => !spared.Contains(id)).ToArray();
            if (consumedIds.Length > 0)
                await SendRemovedSynced(player, consumedIds,
                    $"0x021c Blood Altar {recipe.Id}: {consumedIds.Length} beasts sacrificed at ritual start",
                    swallowErrors: true);
            altar.PresentationActive = true;
            Keep(player, altar);
            await AreaEnvironments.Set(player, RitualEnvironmentKey, MenagerieBattleEnvironment, 0f,
                $"0x00df Menagerie_Hub_Battle (row {MenagerieBattleEnvironment})");
            foreach (var client in Clients(player))
            {
                await TrySend(client, InstanceInventories.InventoryPermissions(BestiaryCraftingInventory, notWritable: true, skipScans: true),
                    "0x00c2 Blood Altar crafting inventory locked");
                await TrySend(client, InstanceNpcs.TextAudio(altar.Id, BloodAltarNpcRow, AltarVoiceStart1),
                    $"0x01c7 Blood Altar Einhar ({AltarVoiceStart1})");
                await TrySend(client, InstanceNpcs.TextAudio(altar.Id, BloodAltarNpcRow, AltarVoiceStart2),
                    $"0x01c7 Blood Altar Einhar ({AltarVoiceStart2})");
            }
            // The client hides the crafter's window itself when the craft is sent (0x140b76230). Anyone else's altar window is
            // closed on the server, so no second craft starts from it; the altar is sealed until the beasts die.
            if (player.ModuleWindow == Window) player.ModuleWindow = null;
            foreach (var peer in Clients(player))
            {
                if (peer.ModuleWindow == Window) peer.ModuleWindow = null;
                await ClearPreviews(peer);
            }
            await ClearPreviews(player);
            await SetSealed(player, altar, true);
            if (!ReferenceEquals(altar.Active, ritual) || !Current(player)) { await AbortSpawn(player, altar, ritual); return; }
            await SetArenaGates(player, altar, closed: true);
            if (!ReferenceEquals(altar.Active, ritual) || !Current(player)) { await AbortSpawn(player, altar, ritual); return; }
            for (int i = 0; i < picked.Count; i++)
            {
                if (!ReferenceEquals(altar.Active, ritual) || !Current(player)) { await AbortSpawn(player, altar, ritual); return; }
                var beast = picked[i];
                (int X, int Y) gate = altar.Gates.Count > 0
                    ? altar.Gates[i % altar.Gates.Count]
                    : (altar.X + 20, altar.Y);
                float facing = (float)Math.Atan2(altar.Y - gate.Y, altar.X - gate.X);
                // A Spirit Beast (Farrul, Saqawal, Fenumus, Craiceann) is released as the unique it is in its own arena.
                var rarity = Monsters.Find(beast.Variety.ToString())?.Id.Contains("SpiritBoss", StringComparison.Ordinal) == true
                    ? MonsterRarity.Unique : beast.Rarity;
                var beastMods = global::Game.MonsterModRolls.Create(beast.Mods, beast.NameWords, rarity, beast.Level);
                if (await world.SpawnMonsterAsync(beast.Variety.ToString(), gate.X, gate.Y,
                        new MonsterSpawnOptions(Level: beast.Level, Rarity: rarity, Rotation: facing, Mods: beastMods)) is not uint id)
                {
                    await AbortSpawn(player, altar, ritual);
                    await modPlayer.Tell("The Blood Altar could not release one of the selected beasts; your beasts have been returned.");
                    return;
                }
                // Track immediately so any fallible daemon/minion spawn or abort tears down this beast too.
                ritual.Alive.Add(id);
                if (player.Area.Monsters.TryGetValue(id, out var monster) || player.Area.DormantRoster.TryGetValue(id, out monster))
                {
                    monster.NoRewards = true;
                    monster.ScheduledEmergeAt = AreaTime(player);
                }
                if (beast.Red)
                {
                    foreach (var mod in beast.Mods)
                        if (BestiaryTables.DaemonMetadata(mod.Hash) is { Length: > 0 } daemon
                            && await world.SpawnMonsterAsync(daemon, gate.X, gate.Y,
                                new MonsterSpawnOptions(Level: beast.Level, Rotation: facing)) is uint daemonId)
                            ritual.Daemons.Add(daemonId);
                    if (BestiaryTables.RedKindFor(beast.Variety) is { Minions.Count: > 0 } kind)
                    {
                        ushort minionRow = BestiaryTables.Draw(kind.Minions, AreaRng(player));
                        if (await world.SpawnMonsterAsync(minionRow.ToString(), gate.X, gate.Y,
                                new MonsterSpawnOptions(Level: beast.Level, Rotation: facing)) is uint minionId)
                            ritual.Alive.Add(minionId);
                    }
                }
                if (!ReferenceEquals(altar.Active, ritual) || !Current(player))
                {
                    await AbortSpawn(player, altar, ritual);
                    return;
                }
                spawned++;
            }
            ritual.Spawning = false;
            if (!ReferenceEquals(altar.Active, ritual) || !Current(player)) { await AbortSpawn(player, altar, ritual); return; }
        }
        catch
        {
            await AbortSpawn(player, altar, ritual);
            throw;
        }
        if (spawned == 0)
        {
            await AbortSpawn(player, altar, ritual);
            await modPlayer.Tell("The Blood Altar could not release the selected beasts; your beasts have been returned.");
            return;
        }
        if (ritual.Alive.Count == 0 && !ritual.Ending)
        {
            // Every spawned beast died before the last spawn finished: complete after the dissolve delay.
            ritual.Ending = true;
            _ = CompleteAfterDelay(player, altar, ritual);
            return;
        }
        module.Log($"{modPlayer.Character} {recipe.Id}: {ritual.Alive.Count} beasts released from the gates");
    }

    static bool Living(Player player, uint id) =>
        player.Area.Monsters.TryGetValue(id, out var m) ? !m.Dead : player.Area.DormantRoster.ContainsKey(id);

    static async Task CompleteAfterDelay(Player near, Altar altar, Ritual ritual)
    {
        var instance = near.Instance;
        try
        {
            await AreaDelay(Carrier(near, ritual, instance) ?? near, 1.5);
            if (!CurrentGameWork || Carrier(near, ritual, instance) is not { } carrier) return;
            await CompleteRitual(carrier, altar, ritual);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            if (ReferenceEquals(altar.Active, ritual)) altar.Active = null;
        }
        finally
        {
            if (ReferenceEquals(altar.Active, ritual)) altar.Active = null;
        }
    }

    static async Task CompleteRitual(Player carrier, Altar altar, Ritual ritual)
    {
        // The crafter left during the delay: Leaving ended the ritual (nothing spent) and opened the altar.
        if (!ReferenceEquals(altar.Active, ritual) || !Current(ritual.Owner)) return;
        try
        {
            await ClearHub(carrier);
            // Only once every released beast is dead does the blood reach the altar and the altar work.
            try
            {
                await SendEffect(carrier, (altar.X, altar.Y), BestiaryEffects.AltarBloodAo, "blood reaches the altar");
                await SendAttachedEffect(carrier, altar.Id, (altar.X, altar.Y), BestiaryEffects.AltarActiveAo, "Blood Altar works");
                await SendAttachedEffect(carrier, altar.Id, (altar.X, altar.Y), BestiaryEffects.AltarSoulBeamAo, "Blood Altar soul beam");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
            foreach (var client in Clients(carrier))
            {
                await TrySend(client, InstanceNpcs.TextAudio(altar.Id, BloodAltarNpcRow, AltarVoiceSuccess1),
                    $"0x01c7 Blood Altar Einhar success ({AltarVoiceSuccess1})");
                await TrySend(client, InstanceNpcs.TextAudio(altar.Id, BloodAltarNpcRow, AltarVoiceSuccess2),
                    $"0x01c7 Blood Altar Einhar success ({AltarVoiceSuccess2})");
            }
            await RemoveRitualDaemons(carrier, ritual);
            await SetSealed(carrier, altar, false);
            await SetArenaGates(carrier, altar, closed: false);
            await EndRitualPresentation(carrier, altar);
            // Checked again after those sends: a crafter who has left gets nothing made on an empty floor
            // (the sacrificed beasts were already consumed when the ritual started).
            if (ReferenceEquals(altar.Active, ritual) && Current(ritual.Owner))
                await Finish(ritual.Module, ritual.Owner, altar, ritual.Recipe, ritual.Picked, ritual.Spared, ritual.Id);
        }
        finally
        {
            if (ReferenceEquals(altar.Active, ritual)) altar.Active = null;
        }
    }

    static async Task RemoveRitualDaemons(Player player, Ritual ritual)
    {
        foreach (uint daemonId in ritual.Daemons)
            await RemoveMonster(player, daemonId, "Blood Altar ritual daemon retired");
        ritual.Daemons.Clear();
    }

    /// <summary>GameEvents.Kill: a released beast's soul bursts and its blood reaches the altar; after the last, the altar works.</summary>
    public static void Killed(KillContext kill)
    {
        if (AltarFor(kill.Player) is not { Active: { } ritual } altar
            || !ritual.Alive.Remove(kill.Monster.ObjectId)) return;
        // The last kill keeps the altar held (Ending) until it has resolved, only once all beasts finished spawning.
        bool last = !ritual.Spawning && !ritual.Ending && ritual.Alive.Count == 0;
        if (last) ritual.Ending = true;
        var instance = kill.Player.Instance;
        kill.Later(async () =>
        {
            try
            {
                if (Carrier(kill.Player, ritual, instance) is { } now)
                    await SendAttachedEffect(now, kill.Monster.ObjectId, kill.At, BestiaryEffects.SoulBurstAo, "released beast's soul");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
            finally
            {
                // Never await the 1.5 s dissolve delay inside kill.Later (GameEvents.RunKill awaits Afterwards sequentially
                // inside the combat/packet handler loop, which would stall lockstep ticks for 1.5 s per beast).
                _ = FinishKillAfterDelay(kill.Player, instance, kill.Monster.ObjectId, kill.At, altar, ritual, last);
            }
        });
    }

    static async Task FinishKillAfterDelay(Player near, InstanceState? instance, uint monsterId, (int X, int Y) cell,
        Altar altar, Ritual ritual, bool last)
    {
        try
        {
            // The body dissolves into the altar's blood, with whatever it summoned (Saqawal's whirlwinds …).
            await AreaDelay(Carrier(near, ritual, instance) ?? near, 1.5);
            if (!CurrentGameWork) return;
            // Whoever is still here carries the updates: the killer may have left meanwhile.
            if (Carrier(near, ritual, instance) is not { } carrier) return;
            await SendEach(Clients(carrier), InstanceEntities.MiscObjectSpawn(1994, miscAnimated: true, coords: cell),
                "0x01ca MenagerieCorpseCleanup (MiscAnimated 1994) at corpse");
            await RemoveMonster(carrier, monsterId, "released beast's body dissolves");
            await RemoveSummons(carrier, monsterId);
            if (!last) return;
            await CompleteRitual(carrier, altar, ritual);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            if (last && ReferenceEquals(altar.Active, ritual)) altar.Active = null;
        }
        finally
        {
            if (last && ReferenceEquals(altar.Active, ritual)) altar.Active = null;
        }
    }

    /// <summary>The client that carries a ritual's updates: the crafter while here, else anyone left in the instance.</summary>
    static Player? Carrier(Player near, Ritual ritual, InstanceState? instance = null)
    {
        instance ??= ritual.Owner.Instance ?? near.Instance;
        if (Current(ritual.Owner) && (instance is null || ReferenceEquals(ritual.Owner.Instance, instance)))
            return ritual.Owner;
        return instance is not null ? LiveAreaPlayer(near, instance) : Clients(near).FirstOrDefault();
    }

    /// <summary>GameEvents.TransferResolved: clear per-connection Bestiary sync state once a transfer succeeds or the
    /// player closes or exits to character select, keeping it intact when a refused transfer leaves the client on the
    /// same session.</summary>
    public static Task TransferResolved(Player player, PendingTransfer _, ControlResponse result) =>
        result.Ok || player.Closed || Volatile.Read(ref player.PendingCharacterSelectExit)
            ? ClearSyncState(player)
            : Task.CompletedTask;

    /// <summary>GameEvents.PlayerLeaving: a ritual whose crafter leaves ends and the altar opens (beasts sacrificed at
    /// ritual start remain spent). The leaving client can no longer be sent to, so whoever remains carries the opening;
    /// with nobody left, the next player to enter opens it (<see cref="Entered"/>).</summary>
    public static async Task Leaving(Player player)
    {
        await ClearPreviews(player);
        if (player.Closed || Volatile.Read(ref player.PendingCharacterSelectExit)) await ClearSyncState(player);
        if (AltarFor(player) is not { Active: { } ritual } altar) return;
        if (ritual.Owner != player)
        {
            if (!player.Closed) await UnlockCraftingInventory(player);
            return;
        }
        bool duringSetup = ritual.Spawning;
        bool postVictory = ritual.Ending;
        ritual.Spawning = false;
        altar.Active = null;
        var account = WorldOf(PlayerOf(player)).AccountData;
        if (duringSetup || postVictory)
        {
            // Setup disconnect (before combat starts) or post-victory disconnect (during the 1.5 s dissolve delay
            // before Finish can commit): refund the payer's reservation instead of silently dropping both reward and beasts.
            BestiaryCaptures.RefundReservation(account, ritual.Id);
        }
        else
        {
            // Explicitly abandoning an active in-progress fight forfeits the sacrificed beasts.
            BestiaryCaptures.ClearReservation(account, ritual.Id);
        }
        if (Clients(player).FirstOrDefault(c => !ReferenceEquals(c, player)) is not { } carrier)
        {
            // Keep Sealed/GatesActive true so the next entrant's RecoverIdleAltar publishes the unseal/open
            // records into AreaObjectRecords instead of replaying closed gates.
            if (player.Instance is not null) Keep(player, altar);
            await RemoveRitualDaemons(player, ritual);
            await EndRitualPresentation(player, altar, departing: player);
            await ClearHub(player);
            return;
        }
        await RemoveRitualDaemons(carrier, ritual);
        await SetSealed(carrier, altar, false);
        await SetArenaGates(carrier, altar, closed: false);
        await EndRitualPresentation(carrier, altar, departing: player);
        await ClearHub(carrier);
    }

    /// <summary>Removes a monster (alive, dormant, or a corpse) from the instance and the client. Network failures on
    /// individual removals are isolated so subsequent actor removals, gate reopening, and settlement always run.</summary>
    static async Task RemoveMonster(Player player, uint id, string why)
    {
        bool shown = player.Area.Monsters.Remove(id, out var m);
        bool dormant = player.Area.DormantRoster.Remove(id, out var dm);
        if (m is not null) { m.Dead = true; m.Life = 0; ++m.ActionGeneration; }
        if (dm is not null) { dm.Dead = true; dm.Life = 0; ++dm.ActionGeneration; }
        player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
        if (shown || dormant) await TryWorldRemoval(player, id, $"[bestiary] 0x{id:x} removed: {why}");
    }

    static async Task RemoveSummons(Player player, uint owner)
    {
        var ids = player.Area.Monsters.Where(p => p.Value.SummonerId == owner || p.Value.OwnerId == owner).Select(p => p.Key)
            .Concat(player.Area.DormantRoster.Where(p => p.Value.SummonerId == owner || p.Value.OwnerId == owner).Select(p => p.Key))
            .Distinct().ToList();
        foreach (var id in ids)
            await RemoveMonster(player, id, $"summoned by released beast 0x{owner:x}");
    }

    /// <summary>The Menagerie hub has no hostile monsters of its own: after a ritual, whatever the released beasts left
    /// (bodies, whirlwinds, their minions, active or dormant) goes. Players' minions and mercenaries stay.</summary>
    static async Task ClearHub(Player player)
    {
        if (!InMenagerie(player)) return;
        var ids = player.Area.Monsters.Where(p => p.Value.OriginallyHostile && p.Value.OwnerId is null).Select(p => p.Key)
            .Concat(player.Area.DormantRoster.Where(p => p.Value.OriginallyHostile && p.Value.OwnerId is null).Select(p => p.Key))
            .Distinct().ToList();
        foreach (var id in ids)
            await RemoveMonster(player, id, "the Blood Altar's ritual is over");
    }

    // ---- the arena's gates -------------------------------------------------------------------------------------------

    static string[] FixtureComponents(string type, string[] fallback) =>
        global::ObjectTypes.All().FirstOrDefault(t => t.Type == type) is { Row: { } row }
            && global::ObjectTypes.Components(row) is { Count: > 0 } components ? [.. components] : fallback;

    /// <summary>Spawns the six fixture objects (ArenaGate, four ArenaSpawnerGate, PitGateTransition) at their fixed
    /// Menagerie coordinates in their idle state (Transitionable 1, unblocked).</summary>
    static async Task CreateArenaFixtures(Player player, Altar altar)
    {
        for (int i = 0; i < MenagerieFixtures.Length; i++)
        {
            if (altar.FixtureIds[i] != 0) continue;
            var f = MenagerieFixtures[i];
            uint id = player.TakeObjectId();
            var components = FixtureComponents(f.Type, f.FallbackComponents);
            var obj = new QuestObject(f.X, f.Y, components, f.Rotation, TransitionState: 1) { Awake = true };
            await SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(f.Type), obj.Blob()),
                $"0x02bb Menagerie fixture {f.Type.Split('/')[^1]} 0x{id:x} at ({f.X}, {f.Y})");
            altar.FixtureIds[i] = id;
        }
        altar.GatesActive = false;
        Keep(player, altar);
        Console.WriteLine($"[bestiary] Menagerie arena fixtures: {{{string.Join(", ", altar.FixtureIds.Select(id => $"0x{id:x}"))}}}");
    }

    static void ApplyFixtureBlockers(Player player, Altar altar, bool active)
    {
        for (int i = 0; i < MenagerieFixtures.Length; i++)
        {
            var f = MenagerieFixtures[i];
            if (!f.Blockage || altar.FixtureIds[i] == 0) continue;
            bool blocked = active && f.Type != ArenaSpawnerGateType;
            if (blocked) player.SetBlocker(altar.FixtureIds[i], f.X, f.Y, f.Blocker);
            else player.RemoveBlocker(altar.FixtureIds[i]);
        }
    }

    /// <summary>Ritual active sets Transitionable state 2 and idle state 1 for all fixtures. The arena gate is blocked
    /// during a ritual; ArenaSpawnerGate fixtures stay unblocked and use state 2 as their open state so beasts can
    /// leave (ArenaGate: 1=open,2=closed; ArenaSpawnerGate: 1=closed,2=open).</summary>
    static async Task SetArenaGates(Player player, Altar altar, bool closed)
    {
        altar.GatesActive = closed;
        Keep(player, altar);
        var clients = Clients(player);
        for (int i = 0; i < MenagerieFixtures.Length; i++)
        {
            var f = MenagerieFixtures[i];
            uint id = altar.FixtureIds[i];
            if (id == 0) continue;
            byte transitionState = (byte)(closed ? 2 : 1);
            bool blocked = closed && f.Blockage && f.Type != ArenaSpawnerGateType;
            if (f.Blockage)
            {
                foreach (var c in clients)
                {
                    if (blocked) c.SetBlocker(id, f.X, f.Y, f.Blocker);
                    else c.RemoveBlocker(id);
                }
                var blockage = InstanceEntities.BlockageUpdate(id, blocked);
                await SendShared(player, clients, blockage,
                    $"0x01c6 Menagerie {f.Type.Split('/')[^1]} 0x{id:x} {(blocked ? "blocks" : "opens")}");
            }
            var transition = InstanceEntities.TransitionableUpdate(id, f.TransitionIndex, transitionState);
            await SendShared(player, clients, transition,
                $"0x02bc Menagerie {f.Type.Split('/')[^1]} 0x{id:x} state {transitionState}");
        }
    }

    /// <summary>Seals/unseals the altar in place: InteractionAction flags 0/1 and Transitionable state 2/1 via 0x02bc.</summary>
    static async Task SetSealed(Player player, Altar altar, bool sealedNow)
    {
        if (altar.Sealed == sealedNow) return;
        altar.Sealed = sealedNow;
        Keep(player, altar);
        var clients = Clients(player);
        // Clear collision before yielding, while the snapshot still belongs to this instance.
        if (!sealedNow && altar.Id != 0) ClearBlockers(clients, altar.Id);
        await SendShared(player, clients, InstanceEntities.ComponentUpdate(altar.Id, altar.InteractionIndex,
                new[] { (byte)(sealedNow ? 0 : 1) }),
            $"0x02bc Blood Altar 0x{altar.Id:x} InteractionAction={(sealedNow ? 0 : 1)}");
        await SendShared(player, clients, InstanceEntities.TransitionableUpdate(altar.Id, altar.TransitionIndex, (byte)(sealedNow ? 2 : 1)),
            $"0x02bc Blood Altar 0x{altar.Id:x} Transitionable={(sealedNow ? 2 : 1)}");
        if (!sealedNow && altar.Id != 0)
        {
            // Reassert clickability if the Transitionable untransition did not restore it.
            await SendShared(player, clients, InstanceEntities.ComponentUpdate(altar.Id, altar.InteractionIndex, new byte[] { 1 }),
                $"0x02bc Blood Altar 0x{altar.Id:x} targetable again");
        }
    }

    static async Task SendEffect(Player player, (int X, int Y) cell, string ao, string what)
    {
        uint id = player.Instance.World.NewMonsterId();
        byte[] create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BestiaryEffects.EffectType),
            BestiaryEffects.EffectBody(cell, 0, ao));
        if (!await SendWorldCreate(player, id, () => create, $"0x02bb create {what} (ServerEffect)", awaitBirth: false)) return;
        _ = RemoveLater(player, id);
    }

    static async Task SendAttachedEffect(Player player, uint parent, (int X, int Y) cell, string ao, string what)
    {
        uint id = player.Instance.World.NewMonsterId();
        var effect = new EffectObject(cell.X, cell.Y, ao) { Parent = parent, Awake = true };
        byte[] create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
        if (!await SendWorldCreate(player, id, () => create, $"0x02bb create {what} attached to 0x{parent:x}", awaitBirth: false)) return;
        _ = RemoveLater(player, id);
    }

    static Task UnlockCraftingInventory(Player client) =>
        TrySend(client, InstanceInventories.InventoryPermissions(BestiaryCraftingInventory, notWritable: false, skipScans: false),
            "0x00c2 Blood Altar crafting inventory unlocked");

    static async Task EndRitualPresentation(Player player, Altar altar, Player? departing = null)
    {
        if (player.Instance is not null)
            await AreaEnvironments.Clear(player, RitualEnvironmentKey, log: "0x00df clear Menagerie_Hub_Battle environment",
                fallbackRows: [MenagerieBattleEnvironment]);
        if (altar.PresentationActive)
        {
            altar.PresentationActive = false;
            if (player.Instance is not null) Keep(player, altar);
        }
        var recipients = Clients(player);
        if (departing is not null && !recipients.Contains(departing)) recipients.Add(departing);
        foreach (var client in recipients) await UnlockCraftingInventory(client);
    }

    static async Task RemoveLater(Player player, uint id)
    {
        var instance = player.Instance;
        try
        {
            await AreaDelay(player, EffectSeconds);
            if (instance is not null && LiveAreaPlayer(player, instance) is { } live)
                await SendWorldRemoval(live, id, $"0x02bd effect 0x{id:x} removed");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
    }

    sealed record Commit(InventoryItem? Changed, bool Removed, InventoryItem? Placed, IReadOnlyList<Item> Ground);

    /// <summary>A free cell around the altar (a ring of 6 to 10 cells, spread by index) for an item that does not stay in it.</summary>
    static async Task DropBeside(Player player, Altar altar, Item item, int index, string label)
    {
        double angle = AreaRng(player).NextDouble() * Math.PI * 2 + index * 1.1;
        int radius = 6 + index % 5;
        var cell = player.Layout.Near((altar.X + (int)Math.Round(Math.Cos(angle) * radius), altar.Y + (int)Math.Round(Math.Sin(angle) * radius)));
        var ground = new WorldItemObject(cell.X, cell.Y, item);
        uint id = player.Instance.Ground.Add(ground, player);
        string? name = ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name;
        await SendGroundItem(player, id, ground,
            $"{label}: drops {ground.Item.StackSize}x {name} at ({cell.X}, {cell.Y})",
            justDropped: true);
    }

    static async Task<uint?> OpenPortal(Player player, Altar altar, string area, BestiaryRecipes.Recipe recipe)
    {
        var world = WorldOf(PlayerOf(player));
        var spot = world.FindOpenSpot((altar.X, altar.Y), minRadius: 8, maxRadius: 20) ?? (altar.X, altar.Y + 10);
        // Six uses, as the map device's portals [ESTIMATE: the recipe's own count is not in the client data].
        if (await world.SpawnPortalAsync(spot.X, spot.Y, area, new PortalOptions(UsesLeft: 6, SpawnReturnPortal: true)) is uint portalId && portalId != 0)
            return portalId;
        await PlayerOf(player).Tell($"The portal {recipe.Description} could not be opened.");
        return null;
    }

    // ---- imprints ----------------------------------------------------------------------------------------------------

    /// <summary>GameEvents.CurrencyUse: an Imprint restores the specific item it was made from to its imprinted modifiers.</summary>
    public static Task UseImprint(CurrencyUseContext use)
    {
        var catalog = ItemsFor(use.Player);
        if (catalog.ById(ImprintType) is not { } type || use.Currency.TypeHash != type.Hash) return Task.CompletedTask;
        if (use.Currency.OriginalItem is not { } stored)
            use.Refusal = "This Imprint holds no item.";
        else if (use.Target.TypeHash != stored.TypeHash || ItemModStats.IsLockedByCorruption(use.Target, catalog.Mods)
            || use.Target.Mirrored || use.Target.Rarity == ItemRarity.Unique)
            use.Refusal = "An Imprint can only be used on the item it was made from.";
        else if (use.Currency.ContentData?.GetValueOrDefault(ImprintIdKey) is not { Length: > 0 } token
            || !string.Equals(use.Target.ContentData?.GetValueOrDefault(ImprintIdKey), token, StringComparison.Ordinal))
            use.Refusal = "This Imprint can only be used on the item it was made from.";
        else
            use.Result = ItemRolls.ClearForesee(use.Target with
            {
                Rarity = stored.Rarity, Mods = stored.Mods, NameWords = stored.NameWords, FracturedCount = stored.FracturedCount,
                Identified = true, Influences = stored.Influences,
            });
        return Task.CompletedTask;
    }
}

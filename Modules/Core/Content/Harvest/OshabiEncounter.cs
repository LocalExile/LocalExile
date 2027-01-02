using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Harvest;

/// <summary>
/// Oshabi, Avatar of the Grove: the Sacred Blossom's grove (WorldAreas HarvestLeagueBoss, garden_boss.arm) or any other
/// place that calls <see cref="Place"/>. A soul tree (soultree.ot) stands at the encounter's point; a click emerges
/// Oshabi (OshabiBoss), whose kit the ordinary boss AI plays. At each life threshold the tree and Oshabi change colour
/// (soultree.ot: 0 none, 1 orange Sacred, 2 blue Primal, 3 green Vivid, 4 red Wild) and the colour's adds spawn while
/// she cannot be damaged. Her death sets HarvestOshabiDefeated for the players present and opens the Groveseed Altar.
/// The encounter is the instance's, saved in its content state.
/// </summary>
public static class OshabiEncounter
{
    public const string AreaId = "HarvestLeagueBoss";
    public const string TreeType = "Metadata/Terrain/Leagues/Harvest/Objects/SoulTree";
    public const string AltarType = "Metadata/MiscellaneousObjects/Descendancy/OshabiDescensionObject";
    public const string BossId = "Metadata/Monsters/LeagueHarvest/Oshabi/OshabiBoss";
    public const string DefeatedFlag = "HarvestOshabiDefeated";
    const string SpawnerType = "Metadata/Terrain/Leagues/Harvest/Objects/OshabiEncounterSpawner";
    const string VineEndType = "Metadata/Terrain/Leagues/Harvest/Objects/OshabiVinePathEndMarker";
    const string SaveKey = "Harvest/oshabi";
    const string FlushedKey = SaveKey + "/flushed";
    const string FlushingKey = SaveKey + "/flushing";
    public const int Orange = 1, Blue = 2, Green = 3, Red = 4;
    // Verified 3.29.3d Environments rows for Oshabi's Sacred Grove encounter.
    const string EnvKey = "oshabi";
    const ushort EnvFinalBoss = 1259, EnvOrange = 1260, EnvBlue = 1261,
        EnvGreen = 1262, EnvRed = 1263, EnvEmerge = 1264;
    const float EnvFade = 2.0f;
    // Verified 3.29.3d MonsterVarieties rows: Oshabi, vines, and vine-summoning daemons.
    const int BossRow = 8658, CombatVineBasic = 8659, HammerVine = 8660, CombatVine = 8661, CombatVineSmall = 8662,
        Groveguard = 8663, PrimalGroveguard = 8664, VolatileOrchard = 8665, RootWall = 8666,
        RedVolatileDaemon = 8667, CrownOfThornsDaemon = 8670, VineSummoningDaemon = 8672, VineProximityDaemon = 8673;
    static readonly System.Collections.Frozen.FrozenSet<int> AddRows =
        System.Collections.Frozen.FrozenSet.ToFrozenSet([
            CombatVineBasic, HammerVine, CombatVine, CombatVineSmall, Groveguard, PrimalGroveguard,
            VolatileOrchard, RootWall, RedVolatileDaemon, CrownOfThornsDaemon, VineSummoningDaemon, VineProximityDaemon,
        ]);
    // [G] Her Emerge: oshabiboss.ot hands the camera back 5.5 s after emerge 1. A colour change: soultree.ot's SwapTo*
    // functions end 3 s after the change. Retail vine-wall cages hold invulnerability for 24 s; post-kill env fade-out
    // and staggered loot begin 7.0 s after death.
    const double EmergeSeconds = 5.5, TransitionSeconds = 3, VineCageSeconds = 24.0,
        PostKillDelay = 7.0, LootStaggerSeconds = 0.11;
    // Retail 5-phase progression: Orange -> Blue -> Green -> Red -> Orange (final).
    static readonly int[] Thresholds = [80, 60, 40, 20];
    static readonly string[] Energy = ["", "energy_orange_stage", "energy_blue_stage", "energy_green_stage", "energy_red_stage"];
    static ushort EnvForColour(int colour) => colour switch
    {
        Blue => EnvBlue, Green => EnvGreen, Red => EnvRed, _ => EnvOrange,
    };

    /// <summary>The object types the Harvest tables load for the encounter (HarvestTables.Objects).</summary>
    internal static readonly HashSet<string> Types = new(StringComparer.Ordinal) { TreeType, AltarType };

    /// <summary>What a placement gives: the Groveseed Altar after the kill, and its log name.</summary>
    public sealed record Options(bool Altar, string Log);

    /// <summary>The encounter's saved state (the instance's content state).</summary>
    public sealed class Saved
    {
        public SacredGrove.GroveObject Tree { get; set; } = new();
        public SacredGrove.GroveObject? Altar { get; set; }
        public List<(int X, int Y)> VineEnds { get; set; } = [];
        public int Level { get; set; }
        public bool AltarOn { get; set; }
        public string Log { get; set; } = "Oshabi";
        /// <summary>The five colours in this fight's order; <see cref="Stage"/> is the current one.</summary>
        public List<int> Colours { get; set; } = [];
        public int Stage { get; set; }
        public uint Boss { get; set; }
        public bool Started { get; set; }
        public bool Emerged { get; set; }
        public bool Done { get; set; }
        public bool PostKillDone { get; set; }
        public bool PostKillEnvFaded { get; set; }
        public List<uint> Adds { get; set; } = [];
    }

    sealed class Encounter
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public Saved? State;
        public GameArea? Area;
        public AreaLayout? Layout;
        public Random Random = new();
        /// <summary>A fight (or its 7 s post-kill epilogue) runs: the tick reads only this otherwise.</summary>
        public volatile bool Running;
        /// <summary>When the current colour's adds come (Clock seconds), NaN when none are due.</summary>
        public double AddsAt = double.NaN;
        /// <summary>When the current colour's environment fades in after the previous colour faded out.</summary>
        public double EnvFadeInAt = double.NaN;
        public int PendingEnvColour;
        /// <summary>Active 24 s vine-wall cage invulnerability window and its barrier monster IDs.</summary>
        public double CageEndsAt = double.NaN;
        public readonly List<uint> CageWalls = [];
        /// <summary>7.0 s post-kill delay for env fade-out and staggered loot drops.</summary>
        public double PostKillAt = double.NaN;
        public bool PostKillEnvFaded;
        public double NextLootAt = double.NaN;
        public (int X, int Y) LootOrigin;
        public readonly List<ItemDrops.Drop> PendingLoot = [];
        public bool LootClosed;
        InstanceState? stoppedInstance;
        int cleaned;
        int flushingClaimed;

        public bool IsStopped => Volatile.Read(ref stoppedInstance) is not null;

        // A hot reload stops the encounter without blocking ModHost._gate: at once when the gate is free, else when
        // the active gate holder calls Exit(). Claim FlushingKey synchronously before Encounters.Clear() so a
        // reloaded encounter sees HasFlushing == true until deferred Clean() finishes or hands off to area.Defer.
        public void Stop(InstanceState instance)
        {
            Running = false;
            if (Interlocked.CompareExchange(ref flushingClaimed, 1, 0) == 0)
                BeginFlushing(instance);
            Volatile.Write(ref stoppedInstance, instance);
            TryClean(inDispose: true);
        }

        public void Exit()
        {
            Gate.Release();
            TryClean(inDispose: false);
        }

        void ReleaseFlushing(InstanceState instance)
        {
            if (Interlocked.Exchange(ref flushingClaimed, 2) == 1)
                EndFlushing(instance);
        }

        void TryClean(bool inDispose)
        {
            while (Volatile.Read(ref stoppedInstance) is { } instance
                && Volatile.Read(ref cleaned) == 0 && Gate.Wait(0))
            {
                try
                {
                    if (Interlocked.Exchange(ref cleaned, 1) == 0) Clean(instance, inDispose);
                }
                finally { Gate.Release(); }
            }
        }

        void Clean(InstanceState instance, bool inDispose)
        {
            bool handoffToDefer = false;
            try
            {
                Running = false;
                bool clearCage = !double.IsNaN(CageEndsAt);
                var area = Area;
                uint bossId = State is { Boss: not 0 } st ? st.Boss : 0;
                CageEndsAt = double.NaN;
                CageWalls.Clear();
                if (clearCage && area is not null && bossId != 0)
                {
                    void ClearBoss(GameArea current)
                    {
                        if (current.Monsters.TryGetValue(bossId, out var boss))
                            CampaignBossHelpers.ClearInvulnerableOnUnload(current, bossId, boss);
                    }
                    if (area.Driven && !area.Owned) area.Defer(ClearBoss);
                    else ClearBoss(area);
                }
                ItemDrops.Drop[] pending;
                lock (PendingLoot)
                {
                    LootClosed = true;
                    pending = [.. PendingLoot];
                    PendingLoot.Clear();
                }
                if (pending.Length > 0)
                {
                    var origin = LootOrigin == default
                        ? (State is { } s ? (s.Tree.X, s.Tree.Y) : default)
                        : LootOrigin;
                    var layout = Layout;
                    if (area is { Driven: true, Owned: false })
                    {
                        area.Defer(_ =>
                        {
                            try { FlushPendingLoot(instance, layout, origin, pending, attributeDropper: true); }
                            finally { ReleaseFlushing(instance); }
                        });
                        handoffToDefer = true;
                    }
                    else
                    {
                        // Never invoke GameEvents ground-item hooks synchronously under ModHost._gate.
                        bool attributeDropper = !inDispose && area is { Owned: true };
                        FlushPendingLoot(instance, layout, origin, pending, attributeDropper);
                    }
                }
            }
            finally
            {
                if (!handoffToDefer) ReleaseFlushing(instance);
            }
        }
    }

    static readonly RuleTable<InstanceState, Encounter> Encounters = new();
    static readonly RuleTable<Player, HashSet<uint>> Presented = new();
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    /// <summary>Stops the running fights' steps and forgets the module's tables (module unload); the saved state brings
    /// a fight back after a reload.</summary>
    public static IDisposable CleanupOnUnload() => new Cleanup();

    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (instance, e) in Encounters)
                e.Stop(instance);
            Encounters.Clear();
            Presented.Clear();
        }
    }

    static void FlushPendingLoot(InstanceState instance, AreaLayout? layout, (int X, int Y) origin,
        ItemDrops.Drop[] pending, bool attributeDropper)
    {
        List<uint> flushed = [];
        try
        {
            foreach (var drop in pending)
            {
                Player? dropper = attributeDropper
                    ? instance.PlayersExcept(0).FirstOrDefault(
                        p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance))
                    : null;
                var raw = (
                    X: origin.X + Random.Shared.Next(-6, 7),
                    Y: origin.Y + Random.Shared.Next(-6, 7));
                var at = layout is not null ? layout.Near(raw) : raw;
                var ground = new WorldItemObject(at.X, at.Y, drop.Item);
                uint itemId;
                if (dropper is not null)
                {
                    try { itemId = instance.Ground.Add(ground, dropper); }
                    catch (Exception ex)
                    {
                        Console.WriteLine(
                            $"[harvest] Oshabi unload drop hook failed ({ex.GetType().Name}: {ex.Message})");
                        itemId = instance.Ground.Add(ground, null);
                    }
                }
                else
                {
                    itemId = instance.Ground.Add(ground, null);
                }
                if (itemId != 0) flushed.Add(itemId);
            }
        }
        finally
        {
            AppendFlushed(instance, flushed);
        }
    }

    static void Keep(Player player, Saved state) => player.Instance.ContentState[SaveKey] = JsonSerializer.Serialize(state, Json);

    static Saved? Restored(Player player) =>
        player.Instance.ContentState.TryGetValue(SaveKey, out string? saved) ? JsonSerializer.Deserialize<Saved>(saved, Json) : null;

    static bool HasFlushed(InstanceState instance) =>
        instance.ContentState.TryGetValue(FlushedKey, out string? saved)
        && JsonSerializer.Deserialize<List<uint>>(saved, Json) is { Count: > 0 };

    static bool HasFlushing(InstanceState instance) =>
        instance.ContentState.TryGetValue(FlushingKey, out string? raw)
        && int.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out int count) && count > 0;

    static void BeginFlushing(InstanceState instance) =>
        instance.ContentState.AddOrUpdate(FlushingKey, "1", (_, existing) =>
            ((int.TryParse(existing, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : 0) + 1)
                .ToString(System.Globalization.CultureInfo.InvariantCulture));

    static void EndFlushing(InstanceState instance)
    {
        while (instance.ContentState.TryGetValue(FlushingKey, out string? existing))
        {
            int cur = int.TryParse(existing, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : 1;
            int next = cur - 1;
            if (next <= 0)
            {
                if (instance.ContentState.TryRemove(new KeyValuePair<string, string>(FlushingKey, existing))) return;
            }
            else if (instance.ContentState.TryUpdate(FlushingKey,
                next.ToString(System.Globalization.CultureInfo.InvariantCulture), existing))
            {
                return;
            }
        }
    }

    static List<uint> LoadFlushed(InstanceState instance) =>
        instance.ContentState.TryGetValue(FlushedKey, out string? saved)
            ? JsonSerializer.Deserialize<List<uint>>(saved, Json) ?? []
            : [];

    static void AppendFlushed(InstanceState instance, List<uint> added)
    {
        if (added.Count == 0) return;
        instance.ContentState.AddOrUpdate(FlushedKey,
            _ => JsonSerializer.Serialize(added, Json),
            (_, existing) =>
            {
                var ids = JsonSerializer.Deserialize<List<uint>>(existing, Json) ?? [];
                ids.AddRange(added);
                return JsonSerializer.Serialize(ids, Json);
            });
    }

    static void RemoveFlushed(InstanceState instance, uint itemId)
    {
        while (instance.ContentState.TryGetValue(FlushedKey, out string? existing))
        {
            var ids = JsonSerializer.Deserialize<List<uint>>(existing, Json) ?? [];
            if (!ids.Remove(itemId)) return;
            if (ids.Count == 0)
            {
                if (instance.ContentState.TryRemove(new KeyValuePair<string, string>(FlushedKey, existing))) return;
            }
            else if (instance.ContentState.TryUpdate(FlushedKey, JsonSerializer.Serialize(ids, Json), existing))
            {
                return;
            }
        }
    }

    /// <summary>GameEvents.AreaGenerated: Oshabi's own grove (the Sacred Blossom's map device area). The tree stands at the
    /// arena's OshabiEncounterSpawner point [G: garden_boss.arm has no soul tree line], else at the level's centre.</summary>
    public static async Task Enter(Player player)
    {
        if (player.Layout.Id != AreaId || MapRunOf(player) is not { } run) return;
        var spawner = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == SpawnerType);
        var at = spawner is null ? player.Layout.Near((player.Layout.GridW / 2, player.Layout.GridH / 2)) : (spawner.X, spawner.Y);
        await Place(player, at, run.Area.Level, new(Altar: true, Log: "Oshabi"));
        await SacredGrove.MarkEnteredGrove(player);
    }

    /// <summary>Creates the instance's encounter once, with the soul tree at <paramref name="tree"/> and its monsters at
    /// <paramref name="level"/>, and shows its objects to <paramref name="player"/>. False when the client data lacks the
    /// tree's type.</summary>
    public static async Task<bool> Place(Player player, (int X, int Y) tree, int level, Options options)
    {
        if (player.Instance is null) return false;
        var e = Encounters.GetOrCreateValue(player.Instance);
        await e.Gate.WaitAsync();
        try
        {
            if (e.IsStopped) return false;
            if (e.State is null && !Load(player, e, () => Build(player, tree, level, options))) return false;
        }
        finally { e.Exit(); }
        await Present(player, e);
        return true;
    }

    // Under the encounter's gate: the saved state, else a new one.
    static bool Load(Player player, Encounter e, Func<Saved?> build)
    {
        var state = Restored(player);
        if (state is null)
        {
            if (build() is not { } built) return false;
            state = built;
            Keep(player, state);
        }
        e.Random = new Random(unchecked((int)(player.Seed ^ 0x4f534842u)) ^ (state.Started ? 7919 : 0));
        e.State = state;
        e.Area = player.Area;
        e.Layout = player.Layout;
        bool hasFlushed = HasFlushing(player.Instance) || HasFlushed(player.Instance);
        e.PostKillEnvFaded = state.PostKillEnvFaded;
        e.Running = state.Started && (!state.PostKillDone || hasFlushed);
        if (state.Started && !state.PostKillDone && !state.PostKillEnvFaded)
        {
            int curColour = state.Colours.Count > 0
                ? state.Colours[Math.Clamp(state.Stage, 0, state.Colours.Count - 1)] : Orange;
            if (state.Emerged)
                AreaEnvironments.EnsureState(player, EnvKey, (EnvEmerge, EnvFade), (EnvFinalBoss, EnvFade),
                    (EnvForColour(curColour), EnvFade));
            else
                AreaEnvironments.EnsureState(player, EnvKey, (EnvEmerge, EnvFade));
        }
        // An emerge or a colour change cut short by a reload: its adds come at once and the gate opens again.
        if (e.Running && !state.Done && (!state.Emerged
            || player.Area.Monsters.TryGetValue(state.Boss, out var boss) && boss.LifePhases is { Active: true }))
            e.AddsAt = AreaTime(player);
        if ((state.Done && !state.PostKillDone) || hasFlushed)
            e.PostKillAt = AreaTime(player);
        return true;
    }

    static Saved? Build(Player player, (int X, int Y) tree, int level, Options options)
    {
        var objects = HarvestTables.Current.Objects;
        if (!objects.ContainsKey(TreeType))
        {
            Console.WriteLine($"[harvest] {options.Log}: client.db has no {TreeType} object type (object-types v12); no encounter");
            return null;
        }
        // Retail phase sequence: Orange (Sacred) -> Blue (Primal) -> Green (Vivid) -> Red (Wild) -> Orange (final).
        List<int> colours = [Orange, Blue, Green, Red, Orange];
        var roomObjects = player.Layout.Level?.RoomObjects ?? [];
        var state = new Saved
        {
            Tree = new()
            {
                Id = player.Instance.World.NewMonsterId(), Type = TreeType, X = tree.X, Y = tree.Y,
                // The full tree (progression 9: OshabiSoulTree.ao), targetable (unlocked 1) and ready (interactable 1).
                States = { ["progression"] = 9, ["interactable"] = 1, ["unlocked"] = 1 },
            },
            VineEnds = [.. roomObjects.Where(o => o.Type == VineEndType).Select(o => (o.X, o.Y))],
            Level = Math.Clamp(level, 1, 100), AltarOn = options.Altar, Log = options.Log, Colours = colours,
        };
        if (options.Altar && objects.ContainsKey(AltarType))
        {
            var point = roomObjects.FirstOrDefault(o => o.Type == AltarType);
            var at = point is null ? player.Layout.Near((tree.X, tree.Y + 30)) : (point.X, point.Y);
            // Hidden until Oshabi dies (OshabiDescensionObject's defaults: enabled 0, visible 0).
            state.Altar = new() { Id = player.Instance.World.NewMonsterId(), Type = AltarType, X = at.X, Y = at.Y, Rotation = point?.Rotation ?? 0 };
        }
        Console.WriteLine($"[harvest] {options.Log}: soul tree at ({tree.X}, {tree.Y}), level {state.Level}, colours "
            + string.Join(",", colours) + $", {state.VineEnds.Count} vine ends" + (state.Altar is { } a ? $", altar at ({a.X}, {a.Y})" : ""));
        return state;
    }

    static IEnumerable<SacredGrove.GroveObject> Objects(Saved state) => state.Altar is { } altar ? [state.Tree, altar] : [state.Tree];

    static async Task Present(Player player, Encounter e)
    {
        SacredGrove.GroveObject[] objects;
        string log;
        await e.Gate.WaitAsync();
        try
        {
            if (e.IsStopped || e.State is not { } state) return;
            objects = [.. Objects(state).Select(o => new SacredGrove.GroveObject
                { Id = o.Id, Type = o.Type, X = o.X, Y = o.Y, Rotation = o.Rotation, States = new(o.States) })];
            log = state.Log;
        }
        finally { e.Exit(); }
        var shown = Presented.GetOrCreateValue(player);
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            foreach (var o in objects)
            {
                if (shown.Contains(o.Id) || SacredGrove.Describe(o) is not var (quest, _)) continue;
                byte[] blob = InstanceEntities.CreateObject(o.Id, InstanceEntities.ObjectTypeHash(o.Type), quest.Blob());
                await SendWorldCreate(player, o.Id, () => blob, $"{log} {o.Type[(o.Type.LastIndexOf('/') + 1)..]} 0x{o.Id:x} at ({o.X}, {o.Y})",
                    wake: true, awaitBirth: false);
                SacredGrove.Block(player, o);
                shown.Add(o.Id);
            }
        }
        finally { Program.ViewOf.Value = previousView; }
        await AreaEnvironments.Sync(player, "0x00df Oshabi environment sync");
    }

    // Under the gate: sets states on the encounter's objects and sends each changed object's StateMachine to the members
    // that have it.
    static async Task SetStates(Player player, Saved state, params (SacredGrove.GroveObject Object, string Name, int Value)[] changes)
    {
        var changed = new List<SacredGrove.GroveObject>();
        foreach (var (o, name, value) in changes)
        {
            o.States[name] = value;
            if (!changed.Contains(o)) changed.Add(o);
        }
        foreach (var member in SacredGrove.Members(player))
        {
            if (!Presented.TryGetValue(member, out var shown)) continue;
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = member;
            try
            {
                foreach (var o in changed)
                {
                    if (!shown.Contains(o.Id) || SacredGrove.Describe(o) is not var (quest, type)) continue;
                    int index = type.Components.ToList().IndexOf("StateMachine");
                    await SendWorldRecord(member, o.Id,
                        InstanceEntities.StateMachineUpdate(o.Id, (byte)index, quest.StateMachine!), null);
                }
            }
            finally { Program.ViewOf.Value = previousView; }
        }
    }

    // Sets Oshabi's own states (oshabiboss.ot) and sends them to the members that see her; a member who creates her
    // later takes them from the instance's record.
    static async Task BossStates(Player player, uint id, params (string Name, int Value)[] changes)
    {
        if (!player.Area.Monsters.TryGetValue(id, out var boss) || boss.States is not { } current || boss.Variety is not { } variety) return;
        foreach (var (name, value) in changes) current = current.Set(name, value);
        var states = boss.States = current;
        if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = states } };
        int component = variety.ComponentsOrBase.ToList().IndexOf("StateMachine");
        if (component < 0) return;
        await global::Game.SendToAreaMembers(
            SacredGrove.Members(player).Where(member => member.Area.Monsters.TryGetValue(id, out var m) && !m.Asleep),
            member => SendWorldRecord(member, id, InstanceEntities.StateMachineUpdate(id, (byte)component, states), null));
    }

    /// <summary>GameEvents.ObjectUse: the soul tree starts the fight; the Groveseed Altar, once open, offers the Oshabi
    /// Bloodline.</summary>
    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is null || !Encounters.TryGetValue(player.Instance, out var e) || e.State is not { } state) return false;
        bool tree = use.TargetId == state.Tree.Id;
        if (!tree && state.Altar?.Id != use.TargetId) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        var target = tree ? state.Tree : state.Altar!;
        Task End(int action) => SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        if (tree ? state.Started : target.States.GetValueOrDefault("enabled") == 0) { await End(player.ActionCount); return true; }
        // [G] The tree is 17 cells across: the player stops at its edge.
        int reach = tree ? 9 : Math.Max(0, StationaryCollision.Resolve(AltarType).Size);
        if (!TryBeginObjectWalk(player, requestedAt, target.X, target.Y, reach, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, target.X, target.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: target.Id), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!tree)
        {
            if (PlayerActionCurrent(player, action) && Descendancies.Find("Oshabi") is { } bloodline)
                await TryOpenBloodlineAltar(player, bloodline.Index);
            await End(action);
            return true;
        }
        await e.Gate.WaitAsync();
        try
        {
            if (e.IsStopped || state.Started || !PlayerActionCurrent(player, action) || player.PlayerLife == 0
                || !PlayerWalk.InWalkUpRange(stop, (target.X, target.Y), reach)) return true;
            await Start(player, e, state);
        }
        finally
        {
            e.Exit();
            await End(action);
        }
        return true;
    }

    // Under the gate: the tree wakes and Oshabi emerges from it.
    static async Task Start(Player player, Encounter e, Saved state)
    {
        if (e.IsStopped) return;
        if (Monsters.Find(BossRow.ToString()) is not { Supported: true } variety)
        {
            Console.WriteLine($"[harvest] {state.Log}: {BossId} cannot be written; no fight");
            return;
        }
        var tree = state.Tree;
        uint id = await SpawnMonster(player, variety, (byte)state.Level, MonsterRarity.Unique, tree.X, tree.Y,
            unrisen: false);
        if (id == 0) return;
        if (e.IsStopped)
        {
            void Retire(GameArea current)
            {
                if (current.Monsters.Remove(id, out var m))
                {
                    CampaignBossHelpers.ClearInvulnerableOnUnload(current, id, m);
                    m.Dead = true;
                    m.Life = 0;
                    m.ActionGeneration++;
                }
            }
            var area = player.Area;
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
            player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
            await global::Game.SendToAreaMembers(SacredGrove.Members(player), member => SendWorldRemoval(member, id));
            return;
        }
        double now = AreaTime(player);
        if (!player.Area.Monsters.TryGetValue(id, out var boss)) return;
        boss.LifePhases = new(Thresholds);
        boss.BusyUntil = Math.Max(boss.BusyUntil, now + EmergeSeconds);
        var at = boss.Walk.Position(now);
        state.Started = true;
        state.Boss = id;
        state.Stage = 0;
        e.Area = player.Area;
        e.Layout = player.Layout;
        e.Running = true;
        e.AddsAt = now + EmergeSeconds;
        Keep(player, state);
        int first = state.Colours[0];
        bool repeat = SacredGrove.Members(player).Any(m => ClientHasQuestFlag(m, DefeatedFlag));
        Console.WriteLine($"[harvest] {CharacterName(player)} woke the soul tree: {state.Log} 0x{id:x} emerges (colour {first}"
            + (repeat ? ", repeat fight" : "") + ")");
        await AreaEnvironments.Set(player, EnvKey, EnvEmerge, EnvFade, "0x00df Oshabi emerge environment");
        if (!e.Running || e.IsStopped) return;
        // soultree.ot: interactable 2 is the fight's start (camera and BossFightStart.ao), disable_interactables hides the
        // tree's marker, oshabi_emerge 1 plays its emerge clip.
        await SetStates(player, state, (tree, "interactable", 2), (tree, "disable_interactables", 1), (tree, "pre_emerge_effects", 1),
            (tree, "oshabi_emerge", 1), (tree, "current_colour", first), (tree, "next_colour", state.Colours[1]));
        if (!e.Running || e.IsStopped) return;
        await BossStates(player, id, ("visible", 1), ("emerge", 1), ("minimap_icon", 1), ("current_colour", first), ("repeat_fight", repeat ? 1 : 0));
        if (!e.Running || e.IsStopped) return;
        if (!repeat && HarvestTables.Current.OshabiBossIntroAudio is var (npcRow, audioRow))
            foreach (var member in SacredGrove.Members(player))
            {
                if (!e.Running || e.IsStopped) return;
                try
                {
                    await Send(member, InstanceNpcs.TextAudio(0, npcRow, audioRow),
                        $"0x01c7 Oshabi HarvestBossIntroOne (NPCs {npcRow}, NPCTextAudio {audioRow})");
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(member, ex)) { }
                if (!e.Running || e.IsStopped) return;
            }
        // Her basic action (oshabiboss.ot Actor basic_action) plays the emerge.
        if (SkillsFor(player).ActionSkillId("Emerge") is { } emerge)
            await global::Game.SendToAreaMembers(SacredGrove.Members(player), member =>
                SendWorldRecord(member, id,
                    InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, emerge, member.NextActionSequence(), 0x0800, id), null));
    }

    /// <summary>GameEvents.AreaTick: the colour changes, their adds, the tree's energy and Oshabi's death.</summary>
    public static async Task Tick(Player player)
    {
        if (player.Instance is null) return;
        if (!Encounters.TryGetValue(player.Instance, out var e))
        {
            // After a module reload: the saved encounter comes back (its objects were shown before).
            if (!player.Instance.ContentState.ContainsKey(SaveKey)) return;
            e = Encounters.GetOrCreateValue(player.Instance);
            await e.Gate.WaitAsync();
            try
            {
                if (e.IsStopped) return;
                if (e.State is null && Load(player, e, () => null))
                    foreach (var member in SacredGrove.Members(player))
                        Presented.GetOrCreateValue(member).UnionWith(Objects(e.State!).Select(o => o.Id));
            }
            finally { e.Exit(); }
        }
        if (e.IsStopped || !e.Running || player.Closed || player.LeavingArea || !e.Gate.Wait(0)) return;
        try
        {
            if (!e.IsStopped && e.Running && e.State is { } state) await Step(player, e, state, AreaTime(player));
        }
        finally { e.Exit(); }
    }

    static async Task Step(Player player, Encounter e, Saved state, double now)
    {
        if (state.Done)
        {
            await StepPostKill(player, e, state, now);
            return;
        }
        var instance = player.Instance;
        var area = e.Area ?? player.Area;
        bool dead = !area.Monsters.TryGetValue(state.Boss, out var boss) || boss.Dead || boss.Life == 0;
        bool begun = false;
        int lifePercent = 100;
        if (!dead)
        {
            lifePercent = (int)((ulong)boss!.Life * 100 / Math.Max(1u, boss.MaxLife));
            if (double.IsNaN(e.AddsAt) && double.IsNaN(e.CageEndsAt) && boss.LifePhases is { Active: false } phases)
                begun = phases.Begin(boss.Life, boss.MaxLife);
        }
        if (dead) { await Death(player, e, state, now); return; }
        var tree = state.Tree;
        if (!double.IsNaN(e.EnvFadeInAt) && now >= e.EnvFadeInAt)
        {
            int envColour = e.PendingEnvColour;
            e.EnvFadeInAt = double.NaN;
            await AreaEnvironments.SetMany(player, EnvKey,
                [(EnvEmerge, EnvFade), (EnvFinalBoss, EnvFade), (EnvForColour(envColour), EnvFade)],
                $"0x00df Oshabi colour {envColour} environment");
            if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
        }
        if (!double.IsNaN(e.CageEndsAt))
        {
            bool wallsAlive = e.CageWalls.Any(wid =>
                area.Monsters.TryGetValue(wid, out var wm) && !wm.Dead && wm.Life > 0);
            if (now >= e.CageEndsAt || !wallsAlive)
            {
                e.CageEndsAt = double.NaN;
                e.CageWalls.Clear();
                CampaignBossHelpers.SetInvulnerable(player, state.Boss, boss!, false);
            }
        }
        if (!double.IsNaN(e.AddsAt))
        {
            if (now < e.AddsAt) return;
            e.AddsAt = double.NaN;
            if (!state.Emerged)
            {
                // soultree.ot: "oshabi sets it to 2 on end Emerge action".
                state.Emerged = true;
                await SetStates(player, state, (tree, "oshabi_emerge", 2));
                if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
                await BossStates(player, state.Boss, ("emerge", 2));
                if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
                await AreaEnvironments.SetMany(player, EnvKey,
                    [(EnvEmerge, EnvFade), (EnvOrange, EnvFade)], "0x00df Oshabi Orange environment");
                if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
                await AreaEnvironments.SetMany(player, EnvKey,
                    [(EnvEmerge, EnvFade), (EnvOrange, EnvFade), (EnvFinalBoss, EnvFade)],
                    "0x00df Oshabi FinalBoss environment");
                if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
            }
            await Adds(player, e, state, state.Colours[state.Stage]);
            if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
            if (area.Monsters.TryGetValue(state.Boss, out var liveBoss)) liveBoss.LifePhases?.Finish();
            Keep(player, state);
            return;
        }
        if (begun)
        {
            int ended = state.Colours[state.Stage];
            state.Stage = Math.Min(state.Stage + 1, state.Colours.Count - 1);
            int colour = state.Colours[state.Stage], next = state.Stage + 1 < state.Colours.Count ? state.Colours[state.Stage + 1] : 0;
            lock (state.Adds) state.Adds.RemoveAll(
                id => !area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0);
            e.AddsAt = now + TransitionSeconds;
            Keep(player, state);
            Console.WriteLine($"[harvest] {state.Log} at {lifePercent}%: colour {ended} -> {colour}");
            await AreaEnvironments.Update(player, EnvKey,
                [(EnvEmerge, EnvFade), (EnvFinalBoss, EnvFade)],
                [(EnvForColour(ended), -EnvFade)],
                $"0x00df Oshabi fade out colour {ended}");
            if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
            e.PendingEnvColour = colour;
            e.EnvFadeInAt = colour == Orange ? now : now + 1.0;
            await SetStates(player, state, (tree, Energy[colour], 12), (tree, "current_colour", colour), (tree, "next_colour", next));
            if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
            await BossStates(player, state.Boss, ("current_colour", colour));
            return;
        }
        // The next colour's energy fills (12 stages, one per tick) as her life falls to the next threshold.
        if (state.Stage + 1 >= state.Colours.Count || state.Stage >= Thresholds.Length) return;
        int from = state.Stage == 0 ? 100 : Thresholds[state.Stage - 1], to = Thresholds[state.Stage];
        int target = Math.Clamp((from - lifePercent) * 12 / Math.Max(1, from - to), 0, 12);
        string energy = Energy[state.Colours[state.Stage + 1]];
        int current = tree.States.GetValueOrDefault(energy);
        if (target > current) await SetStates(player, state, (tree, energy, current + 1));
    }

    static async Task StepPostKill(Player player, Encounter e, Saved state, double now)
    {
        var instance = player.Instance;
        bool flushing = HasFlushing(instance);
        var flushed = LoadFlushed(instance);
        if (state.PostKillDone && !flushing && flushed.Count == 0) { e.Running = false; return; }
        if (!e.Running || double.IsNaN(e.PostKillAt) || now < e.PostKillAt) return;
        if (!e.PostKillEnvFaded)
        {
            e.PostKillEnvFaded = true;
            state.PostKillEnvFaded = true;
            Keep(player, state);
            int curColour = state.Colours.Count > 0
                ? state.Colours[Math.Clamp(state.Stage, 0, state.Colours.Count - 1)] : Orange;
            await AreaEnvironments.Clear(player, EnvKey, -EnvFade, "0x00df Oshabi post-kill fade-out",
                [EnvFinalBoss, EnvEmerge, EnvForColour(curColour)]);
            if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
            e.NextLootAt = now;
        }
        if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
        while (flushed.Count > 0)
        {
            if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
            var current = SacredGrove.Members(player).FirstOrDefault();
            if (current is null) return;
            uint itemId = flushed[0];
            bool goneOrShown;
            if (current.Instance.Ground.Get(itemId) is not { } ground || current.Area.Objects.Has(itemId))
            {
                goneOrShown = true;
            }
            else
            {
                bool sent;
                try
                {
                    sent = await SendWorldCreate(current, itemId,
                        () => GroundItemPresentation(current, itemId, justDropped: true, ground, includeWake: false),
                        "Oshabi reloaded drop", wake: true);
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(current, ex))
                {
                    return;
                }
                if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
                goneOrShown = sent
                    || current.Instance.Ground.Get(itemId) is null
                    || current.Area.Objects.Has(itemId);
            }
            if (!goneOrShown || !e.Running || !ReferenceEquals(player.Instance, instance)) return;
            flushed.RemoveAt(0);
            RemoveFlushed(instance, itemId);
        }
        if (!e.Running || !ReferenceEquals(player.Instance, instance)) return;
        var dropper = SacredGrove.Members(player).FirstOrDefault();
        ItemDrops.Drop? next = null;
        int remaining;
        lock (e.PendingLoot)
        {
            remaining = e.PendingLoot.Count;
            if (dropper is not null && remaining > 0 && (double.IsNaN(e.NextLootAt) || now >= e.NextLootAt))
            {
                next = e.PendingLoot[0];
                e.PendingLoot.RemoveAt(0);
                remaining--;
            }
        }
        if (next is not null)
        {
            e.NextLootAt = now + LootStaggerSeconds;
            var origin = e.LootOrigin == default ? (state.Tree.X, state.Tree.Y) : e.LootOrigin;
            var at = dropper!.Layout.Near((
                origin.X + e.Random.Next(-6, 7),
                origin.Y + e.Random.Next(-6, 7)));
            var ground = new WorldItemObject(at.X, at.Y, next.Item);
            uint itemId = dropper.Instance.Ground.Add(ground, dropper);
            if (itemId != 0)
            {
                try
                {
                    await SendGroundItem(dropper, itemId, ground, $"Oshabi {next.Type.Name}", justDropped: true);
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(dropper, ex)) { }
            }
            return;
        }
        if (remaining > 0 || HasFlushing(instance) || HasFlushed(instance) || !e.Running) return;
        state.PostKillDone = true;
        e.Running = false;
        Keep(player, state);
    }

    // The seed colour (HarvestTables: 1 Wild red, 2 Vivid green, 3 Primal blue) of a phase's Harvest monsters; the Sacred
    // phase has none of its own.
    static int SeedColour(int colour, Random random) => colour switch
    {
        Red => HarvestTables.Red, Green => HarvestTables.Green, Blue => HarvestTables.Blue, _ => 1 + random.Next(3),
    };

    // Under the gate: the colour's adds. [W] Sacred: a Root Wall cage around a player; Primal: Volatile Orchards;
    // Vivid: a Vine Hammer; Wild: her own kit. Every colour: two Groveguard Vines at the vine paths' ends and Harvest
    // monsters of the colour.
    static async Task Adds(Player player, Encounter e, Saved state, int colour)
    {
        var area = e.Area ?? player.Area;
        var layout = e.Layout ?? player.Layout;
        var random = e.Random;
        var tables = HarvestTables.Current;
        double now = AreaTime(player);
        var centre = area.Monsters.TryGetValue(state.Boss, out var boss)
            ? boss.Walk.Position(now) : (state.Tree.X, state.Tree.Y);
        var alive = SacredGrove.Members(player).FirstOrDefault(m => m.PlayerLife > 0) ?? player;
        var near = alive.Walk.Position(now);
        var life = new MonsterModSet([], [], new MonsterModEffects(new Dictionary<uint, int>
        {
            [SacredGrove.LevelMoreLife] = tables.MoreLife(state.Level),
        }.Where(kv => kv.Value != 0).ToDictionary()));
        int spawned = 0, lost = 0;
        var skipped = new HashSet<string>();
        async Task<uint> Spawn(
            int row, (int X, int Y) at, MonsterRarity rarity = MonsterRarity.Normal, bool established = false)
        {
            if (!e.Running) return 0;
            // The ticking player may take a portal mid-colour: the rest come through another player still here.
            if (SacredGrove.Members(player).FirstOrDefault() is not { } by) { lost++; return 0; }
            if (Monsters.Find(row.ToString()) is not { Supported: true } variety)
            {
                skipped.Add(row.ToString());
                return 0;
            }
            uint id = await SpawnMonster(by, variety, (byte)state.Level, rarity, at.X, at.Y,
                alone: false, extraMods: life, placement: established ? MonsterPlacement.Established : MonsterPlacement.Proposed);
            if (id == 0) return 0;
            lock (state.Adds) state.Adds.Add(id);
            spawned++;
            return id;
        }
        (int X, int Y) Around((int X, int Y) at, double radius, double angle) => layout.Near((
            (int)Math.Round(at.X + Math.Cos(angle) * radius),
            (int)Math.Round(at.Y + Math.Sin(angle) * radius)));
        switch (colour)
        {
            case Orange:
                // Retail vine-wall cage (OshabiVineBarrier + daemons) + 24 s invulnerability.
                e.CageWalls.Clear();
                for (int i = 0; i < 8; i++)
                {
                    if (!e.Running) return;
                    uint wallId = await Spawn(RootWall, Around(near, 10, i * Math.Tau / 8), established: true);
                    if (!e.Running) return;
                    if (wallId != 0) e.CageWalls.Add(wallId);
                }
                await Spawn(CrownOfThornsDaemon, Around(near, 12, random.NextDouble() * Math.Tau));
                for (int i = 0; i < 2; i++)
                {
                    await Spawn(VineSummoningDaemon,
                        Around(centre, 18 + random.Next(10), random.NextDouble() * Math.Tau));
                    await Spawn(VineProximityDaemon, Around(near, 14 + random.Next(8), random.NextDouble() * Math.Tau));
                }
                for (int i = 0; i < 2; i++)
                    await Spawn(CombatVine, Around(centre, 14 + random.Next(10), random.NextDouble() * Math.Tau));
                for (int i = 0; i < 3; i++)
                    await Spawn(CombatVineSmall, Around(near, 12 + random.Next(8), random.NextDouble() * Math.Tau));
                if (!e.Running) return;
                if (e.CageWalls.Count > 0
                    && area.Monsters.TryGetValue(state.Boss, out var cageBoss) && !cageBoss.Dead
                    && SacredGrove.Members(player).FirstOrDefault() is { } cageActor)
                {
                    e.CageEndsAt = now + VineCageSeconds;
                    CampaignBossHelpers.SetInvulnerable(cageActor, state.Boss, cageBoss, true);
                }
                break;
            case Blue:
                for (int i = 0, n = 3 + random.Next(3); i < n; i++)
                    await Spawn(VolatileOrchard, Around(centre, 15 + random.Next(15), random.NextDouble() * Math.Tau));
                for (int i = 0; i < 2; i++)
                    await Spawn(VineSummoningDaemon,
                        Around(centre, 18 + random.Next(10), random.NextDouble() * Math.Tau));
                break;
            case Green:
                await Spawn(HammerVine, Around(near, 8, random.NextDouble() * Math.Tau));
                for (int i = 0; i < 2; i++)
                {
                    await Spawn(CombatVine, Around(centre, 14 + random.Next(10), random.NextDouble() * Math.Tau));
                    await Spawn(CombatVineSmall, Around(near, 12 + random.Next(8), random.NextDouble() * Math.Tau));
                    await Spawn(VineProximityDaemon, Around(near, 14 + random.Next(8), random.NextDouble() * Math.Tau));
                }
                break;
            case Red:
                for (int i = 0; i < 3; i++)
                    await Spawn(RedVolatileDaemon, Around(near, 14 + random.Next(10), random.NextDouble() * Math.Tau));
                for (int i = 0; i < 2; i++)
                    await Spawn(VineSummoningDaemon,
                        Around(centre, 18 + random.Next(10), random.NextDouble() * Math.Tau));
                break;
        }
        for (int i = 0; i < 2; i++)
            await Spawn(colour == Blue ? PrimalGroveguard : Groveguard, state.VineEnds.Count > 0
                ? state.VineEnds[random.Next(state.VineEnds.Count)] : Around(centre, 25, random.NextDouble() * Math.Tau));
        int seedColour = SeedColour(colour, random);
        for (int i = 0, n = 4 + random.Next(3); i < n; i++)
        {
            var rows = tables.ByColourTier[seedColour][1 + random.Next(2)];
            if (rows.Length == 0 || tables.SeedRow(rows[random.Next(rows.Length)]) is not { } seed) continue;
            await Spawn(seed.Monster, Around(centre, 20 + random.Next(12), random.NextDouble() * Math.Tau));
        }
        Console.WriteLine($"[harvest] {state.Log} colour {colour}: {spawned} adds"
            + (lost > 0 ? $", {lost} not spawned (no player left in the area)" : "")
            + (skipped.Count > 0 ? $", skipped unsupported varieties {string.Join(",", skipped)}" : ""));
    }

    // Under the gate: Oshabi died.
    static async Task Death(Player player, Encounter e, Saved state, double now)
    {
        e.AddsAt = double.NaN;
        e.EnvFadeInAt = double.NaN;
        e.CageEndsAt = double.NaN;
        e.CageWalls.Clear();
        if (player.Area.Monsters.TryGetValue(state.Boss, out var deadBoss))
            CampaignBossHelpers.SetInvulnerable(player, state.Boss, deadBoss, false);
        state.Done = true;
        state.PostKillEnvFaded = false;
        e.PostKillAt = now + PostKillDelay;
        e.PostKillEnvFaded = false;
        Keep(player, state);
        var members = SacredGrove.Members(player).ToList();
        if (Descendancies.Find("Oshabi") is { } bloodline)
            RecordBloodlineDefeat(player, bloodline.Index, members);
        Console.WriteLine($"[harvest] {state.Log} defeated; {DefeatedFlag} for {string.Join(", ", members.Select(CharacterName))}");
        await SetStates(player, state, (state.Tree, "oshabi_death", 1), (state.Tree, "reset_colour", 1));
        foreach (var member in members)
            await SetQuestFlags(member, [DefeatedFlag]);
        if (state.AltarOn && state.Altar is { } altar)
            await SetStates(player, state, (altar, "visible", 1), (altar, "enabled", 1));
        if (player.Layout.Id == AreaId)
            await GameEvents.RunMapObjectiveCompleted(player, state.Log);
        uint[] adds;
        // Her own kit summons Vine Hammers (the boss AI, not Adds): they go with the encounter's adds.
        lock (state.Adds)
        {
            adds = [.. state.Adds.Union(player.Area.Monsters.Where(kv => !kv.Value.Dead && kv.Value.Variety?.Row is { } row && AddRows.Contains(row))
                .Select(kv => kv.Key))];
            state.Adds.Clear();
        }
        foreach (uint id in adds)
        {
            if (player.Area.Monsters.Remove(id, out var m)) { m.Dead = true; m.Life = 0; m.ActionGeneration++; }
            player.Instance.World.MonsterOrigins.TryRemove(id, out _);
            await global::Game.SendToAreaMembers(members, member => SendWorldRemoval(member, id));
        }
        if (!e.Running) return;
        Keep(player, state);
    }

    sealed record RewardTable(DropDataProvider.Snapshot Source, (string Item, double Weight)[] Uniques,
        (string Item, string Kind, double Chance)[] Others);
    static RewardTable? _rewards;

    // Oshabi's world.db drop_boss_items rows, read once per published snapshot.
    static RewardTable Rewards(DropDataProvider.Snapshot snapshot)
    {
        if (Volatile.Read(ref _rewards) is { } cached && ReferenceEquals(cached.Source, snapshot)) return cached;
        var uniques = new List<(string, double)>();
        var others = new List<(string, string, double)>();
        if (!snapshot.Bosses.TryGetValue(BossId, out var row) || row.Enabled)
            foreach (var item in snapshot.BossItems.Values)
            {
                if (item.BossId != BossId || (item.OverrideChance ?? item.Chance) is not double chance || chance <= 0) continue;
                if (item.ItemKind == "unique") uniques.Add((item.ItemId, chance));
                else others.Add((item.ItemId, item.ItemKind, Math.Min(1, chance)));
            }
        var table = new RewardTable(snapshot, [.. uniques], [.. others]);
        Volatile.Write(ref _rewards, table);
        return table;
    }

    /// <summary>GameEvents.Drops: Oshabi's rewards besides the server's own drops. Her unique rows are the shares of one
    /// guaranteed unique; every other row rolls by itself (currency as a stack). Runs per kill: outside an Oshabi
    /// instance it costs one table lookup.</summary>
    public static void Drops(DropRoll drop)
    {
        if (drop.Player.Instance is not { } instance || !Encounters.TryGetValue(instance, out var e) || e.State is not { Boss: not 0 } state
            || drop.Monster.ObjectId != state.Boss) return;
        var table = Rewards(DropDataProvider.Default.Current);
        var random = AreaRng(drop.Player);
        double total = 0;
        foreach (var (_, weight) in table.Uniques) total += weight;
        if (total > 0)
        {
            double pick = random.NextDouble() * total;
            string chosen = table.Uniques[^1].Item;
            foreach (var (item, weight) in table.Uniques)
            {
                if (pick < weight) { chosen = item; break; }
                pick -= weight;
            }
            drop.Items.Add(chosen);
        }
        foreach (var (item, kind, chance) in table.Others)
        {
            if (random.NextDouble() >= chance) continue;
            if (kind == "currency") drop.Stacks.Add((item, 1));
            else drop.Items.Add(item);
        }
        Console.WriteLine($"[harvest] {state.Log} rewards: " + string.Join(", ", drop.Items.Concat(drop.Stacks.Select(s => s.Item))));
        // Retail delays Oshabi's loot drop by 7.0 s after kill (synced with env fade-out) and staggers items.
        var origin = (drop.Monster.X, drop.Monster.Y);
        drop.AddPlacing(drops =>
        {
            if (drops.Count == 0) return;
            lock (e.PendingLoot)
            {
                if (e.LootClosed || !e.Running) return;
                e.LootOrigin = origin;
                e.PendingLoot.AddRange(drops);
            }
            drops.Clear();
        });
    }
}

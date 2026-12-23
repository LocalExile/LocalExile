using GameServer.Modules.Social;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using static Game;
using static Program;

namespace GameServer.Modules.Shrines;

/// <summary>Physical shrines belong to the retained instance. Each player owns their own timed buffs and effects.</summary>
public static class ShrineManager
{
    /// <summary>How close (cells) a monster must be for the unclaimed shrine's enter/leave steps.</summary>
    const int NearbyRadius = 20;

    /// <summary>The Shrine component's "no shrine" key (0x141e3e0c0: 0xff): the client draws no icon over the object and
    /// it is no longer a shrine to interact with, while the object, its model and its collision stay.</summary>
    const int NoShrineRow = 0xff;

    /// <summary>A claimed shrine's buff: the instance the client shows, the token that owns it, and its effect.</summary>
    sealed class ActiveBuff
    {
        public required ShrineInstance Shrine;
        public ushort Instance;
        public int Token;
        /// <summary>When the buff ends, on the connection clock: the tick ends it, so no timer outlives the area.</summary>
        public double StartedAt, EndsAt;
    }

    sealed class SharedArea
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Dictionary<uint, ShrineInstance> Instances = [];
        // The shrines the area's clients were shown (each one the area's object, created once), spent, and guard-spawned.
        public readonly HashSet<uint> Shown = [], Spent = [], GuardsSpawned = [];
        public readonly Dictionary<uint, Action<double>> LesserActiveUntil = [];
        // Scratch belongs to the area driver, under Gate even across effect callbacks.
        public readonly List<EntityId> Candidates = [];
        public readonly HashSet<uint> Inside = [];
        public readonly List<uint> Entered = [], Left = [];
        public bool Spawned;
    }

    sealed class AreaState(SharedArea area)
    {
        public SharedArea Area = area;
        public Dictionary<uint, ShrineInstance> Instances => Area.Instances;
        public readonly Dictionary<ushort, ActiveBuff> Buffs = [];
        public readonly List<(ushort Row, ActiveBuff Buff)> BuffScratch = [];
        public readonly List<int> PendingKillShrineDurations = [];
        public readonly List<int> PendingKillScratch = [];
        public int PendingKillShrineCount;
        public double NextAscendancyShrineAt;
        public string? LastAscendancyShrine;
        public double NextPeriodicShrineAt;
        public double NextBloodShrineAt;
        public int Token;
    }

    /// <summary>Base duration in seconds for periodic random shrine grants (ClientStrings ReminderTextRandomShrineDuration).</summary>
    public const int RandomShrineBaseDurationSeconds = 20;

    static readonly string[] BloodShrineIds =
        ["BloodShrineRat", "BloodShrineSwarm", "BloodShrineToad", "BloodShrineCrow", "BloodShrineBat"];

    public static IReadOnlyList<ShrineCatalog.ShrineDefinition> BloodShrines =>
        [.. ShrineCatalog.All.Where(s => BloodShrineIds.Contains(s.Id))];

    static readonly ConditionalWeakTable<InstanceState, SharedArea> Areas = new();
    static readonly ConditionalWeakTable<Player, AreaState> States = new();
    public static bool HasBuff(Player player, ushort buffRow) => HasBuffAt(player, buffRow, AreaTime(player));

    internal static bool HasBuffAt(Player player, ushort buffRow, double at) =>
        !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && States.TryGetValue(player, out var state)
        && state.Buffs.TryGetValue(buffRow, out var buff) && buff.StartedAt <= at && at < buff.EndsAt;
    static AreaState Of(Player player) => States.GetValue(player,
        c => new(c.Instance is { } instance ? Areas.GetOrCreateValue(instance) : new()));
    static string ClaimKey(ShrineInstance shrine) => shrine.Definition.Lesser ? $"Shrines/used-lesser/{shrine.ObjectId}"
        : $"Shrines/used/{shrine.At.X}/{shrine.At.Y}";
    sealed record KeptLesser(string Type, int X, int Y, double Until);
    static Player[] Members(Player player) => States.Where(p => ReferenceEquals(p.Value.Area, Of(player).Area)
        && !p.Key.Closed && !p.Key.LeavingArea).Select(p => p.Key).ToArray();

    static bool IsAreaShrineDriver(Player player, SharedArea area)
    {
        if (!player.Connection.PlayerSent) return false;
        if (player.Instance is { } inst)
        {
            var snapshot = inst.Presence.PlayersSnapshot;
            bool sawSelf = false;
            for (int i = 0; i < snapshot.Length; i++)
            {
                var c = snapshot[i];
                if (ReferenceEquals(c, player)) { sawSelf = true; continue; }
                if (c.Id < player.Id && !c.Closed && !c.LeavingArea && c.Connection.PlayerSent
                    && States.TryGetValue(c, out var st) && ReferenceEquals(st.Area, area))
                    return false;
            }
            if (sawSelf) return true;
        }
        foreach (var (c, st) in States)
            if (c.Id < player.Id && ReferenceEquals(st.Area, area) && !c.Closed && !c.LeavingArea && c.Connection.PlayerSent)
                return false;
        return true;
    }

    /// <summary>Areas whose rooms' own shrine lines stand although random league content may not roll there
    /// (AllowsRandomLeagueEncounters): an Allflame encounter area, where the Brine King's Domain rooms place three each
    /// (coralreef_brinekingshrines_01/02.arm) and no other room places any.</summary>
    static bool RoomShrinesOnly(ushort areaHash) => AreaTerrainPlugins.Of(areaHash)?.Name == "DeepwaterPlugin";

    public static async Task SpawnArea(Player player)
    {
        var state = Of(player);
        await state.Area.Gate.WaitAsync();
        try
        {
            if (!state.Area.Spawned)
            {
                state.Area.Spawned = true;
                if ((AllowsRandomLeagueEncounters(player) || RoomShrinesOnly(player.Layout.Hash))
                    && player.Layout.Walkable is { } walk
                    && ServerLevels.For(player.Layout.Id, player.Seed) is { } level)
                    foreach (var placed in MapShrines.Plan(level.RoomObjects, walk, player.Seed, MapModsOf(player))
                        .Where(p => !player.Layout.InFeatureArea(p.X, p.Y)))
                        await Create(player, NewInstance(placed.Shrine, placed.X, placed.Y, placed.Rotation, placed.Model), spawnGuards: false);
                if (player.Instance is { } instance)
                    foreach (var (key, value) in instance.ContentState.Where(p => p.Key.StartsWith("Shrines/lesser/", StringComparison.Ordinal)).ToArray())
                    {
                        var kept = JsonSerializer.Deserialize<KeptLesser>(value)!;
                        uint id = uint.Parse(key["Shrines/lesser/".Length..]);
                        if (kept.Until <= AreaTime(player))
                        {
                            instance.ContentState.TryRemove(key, out _);
                            if (state.Area.LesserActiveUntil.Remove(id, out var expiredCallback))
                                expiredCallback(kept.Until);
                            if (state.Area.Shown.Remove(id)) await SendWorldRemoval(player, id, null);
                            continue;
                        }
                        if (ShrineCatalog.Find(kept.Type) is not { Lesser: true } type)
                        {
                            state.Area.LesserActiveUntil.Remove(id);
                            continue;
                        }
                        var lesser = NewInstance(type, kept.X, kept.Y, 0, null);
                        lesser.ExpiresAt = kept.Until;
                        if (state.Area.LesserActiveUntil.TryGetValue(id, out var callback))
                            lesser.UpdateActiveUntil = callback;
                        await Create(player, lesser, id);
                    }
            }
            foreach (var shrine in state.Instances.Values) await Present(player, shrine);
        }
        finally { state.Area.Gate.Release(); }
    }

    static ShrineInstance NewInstance(ShrineCatalog.ShrineDefinition definition, int x, int y, float rotation, string? model)
    {
        var registered = ShrineRegistry.Find(definition.Id);
        return new()
        {
            Definition = definition,
            At = (x, y),
            Rotation = rotation,
            Model = registered?.Model ?? model,
            Before = ShrineRegistry.Before(definition),
            After = ShrineRegistry.After(definition),
            Stats = registered?.PlayerStats ?? definition.Stats,
            Duration = registered?.Duration ?? definition.Duration,
        };
    }

    /// <summary>Creates one shrine object at its cell and registers it for clicks. The Shrines row goes in the object's
    /// Shrine component (the client draws that row's buff icon over it), so the icon and the buff the click grants are
    /// one value.</summary>
    static async Task Create(Player player, ShrineInstance shrine, uint restoredId = 0, bool spawnGuards = true)
    {
        uint id = restoredId != 0 ? restoredId : !shrine.Definition.Lesser && player.Instance is { } instance
            ? uint.Parse(instance.ContentState.GetOrAdd($"Shrines/id/{shrine.At.X}/{shrine.At.Y}", _ => player.TakeObjectId().ToString()))
            : player.TakeObjectId();
        shrine.ObjectId = id;
        if (shrine.Definition.Lesser && player.Instance is { } owner)
            owner.ContentState[$"Shrines/lesser/{id}"] = JsonSerializer.Serialize(new KeptLesser(shrine.Definition.Id,
                shrine.At.X, shrine.At.Y, shrine.ExpiresAt));
        if (player.Instance?.HasState(ClaimKey(shrine)) == true) shrine.State = ShrineState.Used;
        Of(player).Instances[id] = shrine;
        await Present(player, shrine);
        if (shrine.State == ShrineState.Inactive)
        {
            bool shouldSpawnGuards = spawnGuards && Of(player).Area.GuardsSpawned.Add(id);
            foreach (var effect in shrine.Before)
                if (shouldSpawnGuards || effect is not GuardedPacksEffect)
                    await effect.OnSpawn(new(player, AreaTime(player)), shrine);
        }
    }

    static async Task Present(Player player, ShrineInstance shrine)
    {
        if (!Of(player).Area.Shown.Add(shrine.ObjectId)) return;
        var obj = new ShrineObject(shrine.At.X, shrine.At.Y, shrine.Rotation, Model: shrine.Model,
            Row: shrine.State == ShrineState.Used ? NoShrineRow : shrine.Definition.Row, Lesser: shrine.Definition.Lesser);
        await SendWorldCreate(player, shrine.ObjectId,
            InstanceEntities.CreateObject(shrine.ObjectId, InstanceEntities.ObjectTypeHash(shrine.Definition.Lesser ? ShrinePlacement.LesserType : ShrinePlacement.Type), obj.Blob()),
            $"create shrine {shrine.Definition.Id} at {shrine.At}");
        await SendWorldRecord(player, shrine.ObjectId, InstanceProtocol.EnterWakeZone(shrine.ObjectId), null);
    }

    public static Task SpawnLesser(Player player, (int X, int Y) at, double seconds, string type) =>
        SpawnLesser(player, at, seconds, type, updateActiveUntil: null);

    internal static async Task<bool> SpawnLesser(Player player, (int X, int Y) at, double seconds, string type,
        Action<double>? updateActiveUntil)
    {
        if (ShrineCatalog.Find(type) is not { Lesser: true } definition || player.Layout.Walkable is not { } walk) return false;
        var state = Of(player);
        await state.Area.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || seconds <= 0) return false;
            var cell = Clear(walk, at.X, at.Y, 4);
            if (!walk(cell.X, cell.Y)) return false;
            var shrine = NewInstance(definition, cell.X, cell.Y, 0, null);
            shrine.ExpiresAt = AreaTime(player) + seconds;
            shrine.UpdateActiveUntil = updateActiveUntil;
            updateActiveUntil?.Invoke(shrine.ExpiresAt);
            await Create(player, shrine);
            if (updateActiveUntil is not null && shrine.State == ShrineState.Inactive)
                state.Area.LesserActiveUntil[shrine.ObjectId] = updateActiveUntil;
            return true;
        }
        finally { state.Area.Gate.Release(); }
    }

    /// <summary>Places one unguarded shrine near its recipient using the ordinary area object and claim path.</summary>
    public static async Task SpawnReward(Player player, string type)
    {
        if (ShrineCatalog.Find(type) is not { } definition || player.Layout.Walkable is not { } walk) return;
        var state = Of(player);
        await state.Area.Gate.WaitAsync();
        try
        {
            var (x, y) = player.Walk.Position(AreaTime(player));
            var cell = Clear(walk, x + ShrinePlacement.ObjectSize + 5, y, ShrinePlacement.ObjectSize + 6);
            await Create(player, NewInstance(definition, cell.X, cell.Y, 0, ShrinePlacement.DefaultModel), spawnGuards: false);
        }
        finally { state.Area.Gate.Release(); }
    }

    /// <summary>Dev (/shrines): the named types, or every basic type, on a ring around the player inside the click
    /// range, so each type's icon, buff and tooltip can be checked in one area instead of hunting a seed that rolls it.</summary>
    public static async Task<int> SpawnAroundPlayer(Player player, IReadOnlyList<string> ids)
    {
        var state = Of(player);
        await state.Area.Gate.WaitAsync();
        try
        {
        if (player.Layout.Walkable is not { } walk) return 0;
        var types = new List<ShrineCatalog.ShrineDefinition>();
        if (ids.Count == 0) types.AddRange(ShrineCatalog.Standard);
        else foreach (string id in ids) types.Add(FindDefinition(id));
        var (px, py) = player.Walk.Position(AreaTime(player));
        int made = 0;
        for (int i = 0; i < types.Count; i++)
        {
            double angle = Math.PI * 2 * i / types.Count;
            var (x, y) = Clear(walk, px + (int)Math.Round(Math.Cos(angle) * (ShrinePlacement.ObjectSize + 5)),
                py + (int)Math.Round(Math.Sin(angle) * (ShrinePlacement.ObjectSize + 5)), ShrinePlacement.ObjectSize + 6);
            var shrine = NewInstance(types[i], x, y, 0, types[i].Lesser ? null : ShrinePlacement.DefaultModel);
            if (types[i].Lesser) shrine.ExpiresAt = AreaTime(player) + 10;
            await Create(player, shrine);
            made++;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} /shrines: {made} shrine(s) created around ({px}, {py})");
        return made;
        }
        finally { state.Area.Gate.Release(); }
    }

    /// <summary>The shrine type an argument names: by Shrines row id, case-insensitive. An unknown id is a refusal,
    /// not a silently missing shrine.</summary>
    static ShrineCatalog.ShrineDefinition FindDefinition(string id) => ShrineCatalog.Find(id) ?? ShrineCatalog.All.FirstOrDefault(s =>
            string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Unknown shrine \"{id}\" (rows: {string.Join(", ", ShrineCatalog.Standard.Select(s => s.Id))}).");

    /// <summary>The nearest walkable cell to (<paramref name="x"/>, <paramref name="y"/>) within
    /// <paramref name="reach"/> rings, or the cell itself when none is (a dev placement still has to draw).</summary>
    static (int X, int Y) Clear(Func<int, int, bool> walk, int x, int y, int reach)
    {
        if (walk(x, y)) return (x, y);
        for (int r = 1; r <= reach; r++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && walk(x + dx, y + dy)) return (x + dx, y + dy);
        return (x, y);
    }

    // ---- Activation -----------------------------------------------------------------------------------------------

    /// <summary>Whether the click was a shrine's. A claim needs an unclaimed shrine of this area; the click is the same
    /// walk-up action a chest or a quest object starts (C→S 0x24): the player walks to the shrine's walk-up range, and only
    /// on arrival does the buff follow. The client holds its action until the server's 0x01ab end, so an unanswered click
    /// leaves it waiting on an action that never finishes.</summary>
    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        var state = Of(player);
        ShrineInstance? shrine;
        await state.Area.Gate.WaitAsync();
        try { state.Instances.TryGetValue(use.TargetId, out shrine); }
        finally { state.Area.Gate.Release(); }
        if (shrine is null) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        int action = BumpPlayerAction(player);
        double now = AreaTime(player);
        int objectSize = shrine.Definition.Lesser ? 2 : ShrinePlacement.ObjectSize;
        var (here, stop, arrive) = player.Walk.WalkUpTo(shrine.At.X, shrine.At.Y, objectSize, now);
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, shrine.At.X, shrine.At.Y, use.SkillId,
                    use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await state.Area.Gate.WaitAsync();
        try
        {
            if (PlayerActionCurrent(player, action) && player.PlayerLife > 0
                && PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), shrine.At, objectSize)
                && shrine.State == ShrineState.Inactive
                && shrine.ExpiresAt > AreaTime(player)
                && (player.Instance is null || player.Instance.SetState(ClaimKey(shrine))))
            {
                // Only arrival claims the shared object; another player may reach it while this player is walking.
                shrine.State = ShrineState.Used;
                var ctx = new ShrineContext(player, AreaTime(player));
                foreach (var effect in shrine.Before) await effect.OnActivation(ctx, shrine);
                await Spent(player, shrine, player.Id);
                uint party = PartyRoster.PartyOf(player);
                foreach (var member in Members(player))
                {
                    if (member.PlayerLife == 0) continue;
                    if (!ReferenceEquals(member, player) && (shrine.Definition.Monster is null || party == 0
                        || PartyRoster.PartyOf(member) != party || Dist(member.Walk.Position(ctx.Now), shrine.At) > NearbyRadius)) continue;
                    // Effects that follow a player must never share their timers, skeletons or art with a party member.
                    var personal = NewInstance(shrine.Definition, shrine.At.X, shrine.At.Y, shrine.Rotation, shrine.Model);
                    personal.ObjectId = shrine.ObjectId;
                    personal.State = ShrineState.Used;
                    personal.ActivatedAt = ctx.Now;
                    await Grant(member, personal, new(member, AreaTime(member)));
                    if (!shrine.Definition.Lesser && !shrine.Definition.PvPOnly
                        && (MapModsOf(member)?.Get(Stat.MapShrinesGrantARandomAdditionalEffect) ?? 0) > 0)
                    {
                        var pool = ShrineCatalog.Standard.Where(s => !string.Equals(s.Id, shrine.Definition.Id, StringComparison.Ordinal)).ToArray();
                        if (pool.Length > 0)
                        {
                            var bonusDef = pool[AreaRng(member).Next(pool.Length)];
                            var bonusShrine = NewInstance(bonusDef, shrine.At.X, shrine.At.Y, shrine.Rotation, shrine.Model);
                            bonusShrine.ObjectId = shrine.ObjectId;
                            bonusShrine.State = ShrineState.Used;
                            bonusShrine.ActivatedAt = ctx.Now;
                            await Grant(member, bonusShrine, new(member, AreaTime(member)));
                        }
                    }
                }
                if (shrine.Definition.Lesser) CleanupLesser(player, state.Area, shrine);
            }
        }
        finally { state.Area.Gate.Release(); }
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }

    static void CleanupLesser(Player player, SharedArea area, ShrineInstance shrine)
    {
        area.Shown.Remove(shrine.ObjectId);
        area.Instances.Remove(shrine.ObjectId);
        area.LesserActiveUntil.Remove(shrine.ObjectId);
        player.Instance?.ContentState.TryRemove($"Shrines/lesser/{shrine.ObjectId}", out _);
        player.Instance?.ContentState.TryRemove(ClaimKey(shrine), out _);
    }

    /// <summary>Updates the shrine's Shrine component in place via S→C 0x2bc (reader 0x1415e49f0) with the claimed flag
    /// and the taker's object id so the client plays the claim clip, ShrineSounds, and Shrines.Description for the
    /// local taker without deleting and recreating the shrine.</summary>
    // A used shrine changes for every client in the area.
    static async Task Spent(Player player, ShrineInstance shrine, uint takerObjectId)
    {
        var area = Of(player).Area;
        if (!area.Spent.Add(shrine.ObjectId)) return;
        area.LesserActiveUntil.Remove(shrine.ObjectId, out var storedCallback);
        (shrine.UpdateActiveUntil ?? storedCallback)?.Invoke(Math.Min(shrine.ExpiresAt, AreaTime(player)));
        shrine.UpdateActiveUntil = null;
        await SendWorldRecord(player, shrine.ObjectId,
            InstanceEntities.ShrineUpdate(shrine.ObjectId, (byte)shrine.Definition.Row, takerObjectId, claimed: true),
            $"0x02bc shrine 0x{shrine.ObjectId:x} {shrine.Definition.Id} claimed by 0x{takerObjectId:x}");
        if (shrine.Definition.Lesser)
            RemoveAfterDelay(player, shrine.ObjectId, 0.8, $"0x02bd remove lesser shrine 0x{shrine.ObjectId:x}");
    }

    /// <summary>Whether this shrine's buff grants a stat the client only reads from the skill panel, so the panel has to
    /// be rebuilt when the buff starts or ends (every other shrine leaves the panel alone: re-sending it mid-fight is a
    /// long message and the client desyncs on it).</summary>
    static bool TouchesSkillPanel(ShrineInstance shrine)
    {
        if (!(Stat.SkillRepeatCount is var repeat) || !(Stat.BaseSpellRepeatCount is var baseRepeat))
            return false;
        return shrine.Stats.Any(s => (s.Key == repeat || s.Key == baseRepeat) && s.Value > 0);
    }

    /// <summary>Grants the shrine's buff for its row's duration and starts its effect. A second shrine of the same row
    /// replaces the first: its buff is removed before the new one, and the older timer cannot remove the newer buff.</summary>
    static async Task Grant(Player player, ShrineInstance shrine, ShrineContext ctx, bool mapGranted = true)
    {
        var state = Of(player);
        var definition = shrine.Definition;
        var playerStats = PlayerStatValues(player);
        int Stat(uint key) => playerStats.GetValueOrDefault(key);
        int duration = Stat(global::Stat.ShrineEffectDurationPlusPct) + (MapModsOf(player)?.Get(global::Stat.MapPlayerShrineEffectDurationPlusPct) ?? 0);
        if (mapGranted && !definition.Lesser) duration += MapModsOf(player)?.Get(global::Stat.MapShrineGrantedPlayerBuffDurationPlusPct) ?? 0;
        shrine.Duration = Math.Clamp(shrine.Duration * Math.Max(0L, 100L + duration) / 100, 0, int.MaxValue);
        int effectPercent = ShrineGearEffects.EffectiveShrineEffectPct(player, Stat, mapGranted && !definition.Lesser);
        if (effectPercent != 0)
            shrine.Stats = shrine.Stats.Select(s => (s.Key, s.Key is global::Stat.HasShrineEffect or global::Stat.AlwaysCrit
                or global::Stat.BaseCannotBeDamaged or global::Stat.BaseCannotBeStunned
                or global::Stat.SelfTakeNoExtraDamageFromCriticalStrikes or global::Stat.GlobalKnockback
                or global::Stat.ExtraGore or global::Stat.SkillRepeatCount
                ? s.Value : (int)Math.Clamp((long)s.Value * Math.Max(0L, 100L + effectPercent) / 100, int.MinValue, int.MaxValue))).ToArray();
        ActiveBuff? previous;
        previous = state.Buffs.GetValueOrDefault(definition.BuffRow);
        if (previous is not null) await EndBuff(player, definition.BuffRow, previous);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        ushort instance;
        int token;
        token = ++state.Token;
        state.Buffs.Remove(definition.BuffRow);
        instance = player.NextBuff++;
        shrine.BuffInstance = instance;
        shrine.BuffToken = token;
        state.Buffs[definition.BuffRow] = new ActiveBuff
        {
            Shrine = shrine, Instance = instance, Token = token,
            StartedAt = ctx.Now, EndsAt = ctx.Now + shrine.Duration,
        };
        Console.WriteLine($"[gateway] shrine {definition.Id} grants " +
            string.Join(", ", shrine.Stats.Select(s => $"0x{s.Key:x}={s.Value}")));
        await Send(player, [], $"0x01c1 shrine {definition.Id} buff {definition.BuffRow} for {shrine.Duration} s",
            atGate: () =>
            {
                if (player.Closed || player.LeavingArea) return null;
                // A new shrine of the row is a new countdown.
                player.Area.Buffs.Set(player.Id, new(definition.BuffRow, player.Id, U68: Buff.Seconds(shrine.Duration)));
                var bytes = new List<byte>();
                // The buff's stats are in the character's sum now, so pools and the panel must follow.
                InvalidatePlayerStatSources(player);
                RecomputePoolsAndSpeed(player);
                bytes.AddRange(PlayerStatsOffFrames(player));
                return [.. bytes];
            });
        // The repeat count a shrine can grant (Echoing's skill_repeat_count) is part of the skill panel, not of the
        // character stats the client re-reads, so the panel is rebuilt for the shrines that grant one and no others:
        // a full rebuild re-sends every gem's skill and the skill bar, which the client cannot take mid-fight.
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (TouchesSkillPanel(shrine)) await SendSkills(player);
        foreach (var effect in shrine.After) await effect.OnBuffApplied(ctx, shrine);
        // Shared like with a nearby party member: only a buff shrine (one with a monster buff), never a spell or lesser one.
        if (mapGranted && definition.Monster is not null)
            await GameEvents.RunShrineBuffGranted(player, definition.BuffRow, shrine.Stats, shrine.Duration);
    }

    /// <summary>Right-click cancellation (C→S 0x004b): ends the active shrine buff published under wire instance
    /// <paramref name="buffInstance"/> when its BuffDefinitions row is marked Removable.</summary>
    public static async Task<bool> CancelBuff(Player player, ushort buffInstance)
    {
        if (buffInstance == 0 || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
        if (player.Area.Buffs.Find(player.Id, buffInstance) is not { } active
            || active.Source != player.Id || !global::Game.IsRemovableBuff(active.Row))
            return false;
        if (!States.TryGetValue(player, out var state)) return false;
        await state.Area.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !state.Buffs.TryGetValue(active.Row, out var buff))
                return false;
            await EndBuff(player, active.Row, buff);
            return true;
        }
        finally { state.Area.Gate.Release(); }
    }

    /// <summary>The buff's duration ending: the icon, its stats and its effect go together, and only if this granted
    /// buff is still the connection's buff of that row (a later shrine of the same row replaced it otherwise). Called
    /// from the tick at <see cref="ActiveBuff.EndsAt"/>, so it stops with the area instead of outliving it.</summary>
    static async Task EndBuff(Player player, ushort row, ActiveBuff buff)
    {
        bool removed = false;
        await Send(player, [], $"0x01c2 shrine buff {row} ends", atGate: () =>
        {
            if (player.Closed || player.LeavingArea) return null;
            var state = Of(player);
            if (!state.Buffs.TryGetValue(row, out var current) || current.Instance != buff.Instance || current.Token != buff.Token) return null;
            state.Buffs.Remove(row);
            removed = true;
            player.Area.Buffs.Clear(player.Id, row, player.Id);
            var bytes = new List<byte>();
            InvalidatePlayerStatSources(player);
            RecomputePoolsAndSpeed(player);
            bytes.AddRange(PlayerStatsOffFrames(player));
            return [.. bytes];
        });
        if (!removed || player.Closed || player.LeavingArea) return;
        if (TouchesSkillPanel(buff.Shrine)) await SendSkills(player);
        var ctx = new ShrineContext(player, AreaTime(player));
        foreach (var effect in buff.Shrine.After) await effect.OnExpired(ctx, buff.Shrine);
    }

    public static Task GrantRandomShrine(Player player, IReadOnlyList<ShrineCatalog.ShrineDefinition> pool,
        int baseDurationSeconds, ShrineContext ctx) =>
        GrantRandomShrine(player, pool, baseDurationSeconds, ctx, false, false);

    static async Task GrantRandomShrine(Player player, IReadOnlyList<ShrineCatalog.ShrineDefinition> pool,
        int baseDurationSeconds, ShrineContext ctx, bool upgrade, bool ascendancy)
    {
        if (pool.Count == 0 || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var state = Of(player);
        var eligible = pool.Where(s => !ascendancy || s.Id != state.LastAscendancyShrine)
            .Select(s => (Kind: s.Id, Definition: upgrade ? GreaterRandomShrine(s) : s)).ToArray();
        if (eligible.Length == 0) return;
        var available = eligible.Where(s => !state.Buffs.ContainsKey(s.Definition.BuffRow)).ToArray();
        var choices = available.Length > 0 ? available : eligible;
        var chosen = choices[AreaRng(player).Next(choices.Length)];
        var here = player.Walk.Position(ctx.Now);
        var personal = NewInstance(chosen.Definition, here.X, here.Y, 0, null);
        personal.State = ShrineState.Used;
        personal.ActivatedAt = ctx.Now;
        personal.Duration = Math.Max(1, baseDurationSeconds);
        await Grant(player, personal, ctx, mapGranted: false);
        if (ascendancy && state.Buffs.GetValueOrDefault(chosen.Definition.BuffRow)?.Shrine == personal)
            state.LastAscendancyShrine = chosen.Kind;
    }

    static ShrineCatalog.ShrineDefinition GreaterRandomShrine(ShrineCatalog.ShrineDefinition shrine) =>
        shrine.Id is "Lightning" or "Cold" or "Skeletons"
            ? ShrineCatalog.Find("Greater" + shrine.Id) ?? shrine : shrine;

    public static void OnKill(KillContext kill)
    {
        if (!kill.PlayerKill || kill.Player.PlayerLife == 0 || kill.Monster.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique))
            return;
        var player = kill.Player;
        var playerStats = PlayerStatValues(player);
        int centiseconds = playerStats.GetValueOrDefault(Stat.GainShrineBuffOnRareOrUniqueKillCentiseconds);
        if (centiseconds <= 0) return;
        var state = Of(player);
        lock (state.PendingKillShrineDurations)
        {
            state.PendingKillShrineDurations.Add(Math.Max(1, centiseconds / 100));
            Volatile.Write(ref state.PendingKillShrineCount, state.PendingKillShrineDurations.Count);
        }
    }

    // ---- Per-tick, stats and cleanup ------------------------------------------------------------------------------

    static (List<uint> Entered, List<uint> Left) Proximity(Player player, SharedArea shared, ShrineInstance shrine, double now)
    {
        var area = player.Area;
        var inside = shared.Inside;
        var entered = shared.Entered;
        var left = shared.Left;
        inside.Clear();
        entered.Clear();
        left.Clear();
        shared.Candidates.Clear();
        using (ProjectileMutation(player, advance: false))
        {
            if (area.Driven && now >= area.Grid.HistoryStart)
            {
                area.Grid.NearWalkers(shrine.At, NearbyRadius + GameArea.WalkSlack, shared.Candidates);
                for (int i = 0; i < shared.Candidates.Count; i++)
                {
                    uint id = shared.Candidates[i].Value;
                    if (area.Monsters.TryGetValue(id, out var m) && m is { Hostile: true, Dead: false, Life: > 0 }
                        && Dist(m.Walk.Position(now), shrine.At) <= NearbyRadius && inside.Add(id) && !shrine.Nearby.Contains(id))
                        entered.Add(id);
                }
            }
            else
            {
                foreach (var (id, m) in area.Monsters)
                    if (m is { Hostile: true, Dead: false, Life: > 0 }
                        && Dist(m.Walk.Position(now), shrine.At) <= NearbyRadius && inside.Add(id) && !shrine.Nearby.Contains(id))
                        entered.Add(id);
            }
        }
        foreach (uint id in shrine.Nearby)
            if (!inside.Contains(id)) left.Add(id);
        // The old proximity query was in object-id order. Only transitions need sorting.
        entered.Sort();
        left.Sort();
        foreach (uint id in left) shrine.Nearby.Remove(id);
        foreach (uint id in entered) shrine.Nearby.Add(id);
        return (entered, left);
    }

    /// <summary>One player tick: the unclaimed shrines' neighbourhood steps (monsters coming near and leaving) and the
    /// active effects. Leaving the area drops everything first.</summary>
    public static async Task Tick(Player player)
    {
        if (player.Closed || player.LeavingArea || player.Paused) return;
        await LesserShrines.Tick(player);
        var state = Of(player);
        await state.Area.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea) return;
            double now = AreaTime(player);
            var ctx = new ShrineContext(player, now);
            if (state.Instances.Count > 0)
            {
                List<ShrineInstance>? expired = null;
                foreach (var s in state.Instances.Values)
                    if (s.ExpiresAt <= now) (expired ??= []).Add(s);
                if (expired is not null)
                    for (int i = 0; i < expired.Count; i++)
                    {
                        var exp = expired[i];
                        exp.State = ShrineState.Used;
                        await Spent(player, exp, 0);
                        if (exp.Definition.Lesser) CleanupLesser(player, state.Area, exp);
                    }
                // One driver for the physical area's hazards and auras, even when a party shares it.
                if (state.Instances.Count > 0 && IsAreaShrineDriver(player, state.Area))
                    foreach (var shrine in state.Instances.Values)
                    {
                        if (shrine.State != ShrineState.Inactive) continue;
                        var (entered, left) = Proximity(player, state.Area, shrine, now);
                        foreach (var effect in shrine.Before)
                        {
                            foreach (uint id in entered) await effect.OnNearbyMonsterEnter(ctx, shrine, id);
                            foreach (uint id in left) await effect.OnNearbyMonsterLeave(ctx, shrine, id);
                            await effect.Tick(ctx, shrine);
                        }
                    }
            }
            if (state.Buffs.Count > 0)
            {
                state.BuffScratch.Clear();
                try
                {
                    foreach (var kv in state.Buffs) state.BuffScratch.Add((kv.Key, kv.Value));
                    for (int i = 0; i < state.BuffScratch.Count; i++)
                    {
                        var (row, buff) = state.BuffScratch[i];
                        if (player.PlayerLife == 0 || buff.EndsAt <= now) await EndBuff(player, row, buff);
                        else foreach (var effect in buff.Shrine.After) await effect.Tick(ctx, buff.Shrine);
                    }
                }
                finally { state.BuffScratch.Clear(); }
            }

            if (player.PlayerLife > 0 && !InTown(player))
            {
                if (Volatile.Read(ref state.PendingKillShrineCount) > 0)
                {
                    state.PendingKillScratch.Clear();
                    try
                    {
                        lock (state.PendingKillShrineDurations)
                        {
                            state.PendingKillScratch.AddRange(state.PendingKillShrineDurations);
                            state.PendingKillShrineDurations.Clear();
                            Volatile.Write(ref state.PendingKillShrineCount, 0);
                        }
                        for (int i = 0; i < state.PendingKillScratch.Count; i++)
                            await GrantRandomShrine(player, ShrineCatalog.Standard, state.PendingKillScratch[i], ctx, upgrade: true, ascendancy: false);
                    }
                    finally { state.PendingKillScratch.Clear(); }
                }

                var playerStats = PlayerStatValues(player);
                int ascendancyMs = playerStats.GetValueOrDefault(Stat.GainShrineBuffEveryXMsFromAscendancy);
                if (ascendancyMs <= 0)
                {
                    state.NextAscendancyShrineAt = 0;
                    state.LastAscendancyShrine = null;
                }
                else if (now >= state.NextAscendancyShrineAt)
                {
                    state.NextAscendancyShrineAt = now + ascendancyMs / 1000.0;
                    await GrantRandomShrine(player, ShrineCatalog.Standard, RandomShrineBaseDurationSeconds, ctx,
                        upgrade: true, ascendancy: true);
                }

                int periodicMs = playerStats.GetValueOrDefault(Stat.GainShrineBuffEveryXMs);
                if (periodicMs <= 0) state.NextPeriodicShrineAt = 0;
                else if (now >= state.NextPeriodicShrineAt)
                {
                    state.NextPeriodicShrineAt = now + periodicMs / 1000.0;
                    await GrantRandomShrine(player, ShrineCatalog.Standard, RandomShrineBaseDurationSeconds, ctx);
                }

                int bloodMs = playerStats.GetValueOrDefault(Stat.GainBloodShrineBuffEveryXMsFromUnique);
                if (bloodMs <= 0) state.NextBloodShrineAt = 0;
                else if (now >= state.NextBloodShrineAt)
                {
                    state.NextBloodShrineAt = now + bloodMs / 1000.0;
                    await GrantRandomShrine(player, BloodShrines, RandomShrineBaseDurationSeconds, ctx);
                }
            }
        }
        finally { state.Area.Gate.Release(); }
    }

    public static async Task LeaveArea(Player player)
    {
        EvolutionShrine.LeaveArea(player);
        if (!States.TryGetValue(player, out var state)) return;
        await state.Area.Gate.WaitAsync();
        try
        {
            var ctx = new ShrineContext(player, AreaTime(player));
            ActiveBuff[] buffs;
            buffs = [.. state.Buffs.Values]; state.Buffs.Clear();
            foreach (var buff in buffs)
                foreach (var effect in buff.Shrine.After) await effect.OnMapUnload(ctx, buff.Shrine);
            States.Remove(player);
            if (!States.Any(p => ReferenceEquals(p.Value.Area, state.Area)))
            {
                foreach (var shrine in state.Instances.Values)
                    foreach (var effect in shrine.Before) await effect.OnMapUnload(ctx, shrine);
                state.Instances.Clear();
                state.Area.Spawned = false;
            }
        }
        finally { state.Area.Gate.Release(); }
    }

    // Module unload also releases effects on monsters that survive the assembly reload. Claim flags live in InstanceState.
    public static IDisposable Lifetime() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, _) in States.ToArray()) LeaveArea(player).GetAwaiter().GetResult();
            Areas.Clear();
        }
    }

    public static Player[] NearbyPlayers(Player player, (int X, int Y) at, double radius) => Members(player)
        .Where(c => c.Connection.PlayerSent && c.PlayerLife > 0 && Dist(c.Walk.Position(AreaTime(c)), at) <= radius).ToArray();

    /// <summary>A standing shrine spell uses the same defenses and death accounting as an enemy spell.</summary>
    public static async Task HitPlayers(Player source, (int X, int Y) at, double radius, DamageType type, DamagePacket packet,
        Func<Player, bool>? accept = null)
    {
        foreach (var player in NearbyPlayers(source, at, radius))
        {
            if (accept is not null && !accept(player)) continue;
            int amount = (int)Math.Clamp(packet.Roll(AreaRng(player)).MinTotal, 0, int.MaxValue);
            if (amount <= 0 || player.Immune || InGracePeriod(player) || !TrySyntheticEnemyHit(player, type, amount, block: true, spell: true, suppress: true, out var hit)) continue;
            if (hit.Damage > 0)
            {
                var stats = PlayerStatValues(player);
                ApplyPlayerAilmentsLocked(player, DamagePacket.Of(type, amount, amount), hit.Taken,
                    false, hit.Blocked, AreaTime(player), stats);
            }
            Note("shrine spell hit");
            await SendPlayerEnergyShield(player);
            if (hit.Mana != hit.ManaBefore)
                await SendPlayerMana(player, "shrine spell mana");
            if (player.PlayerLife == 0) await PlayerDied(player, "death from shrine spell");
        }
    }

    /// <summary>The claimed shrines' buff stats in the character's sum (<see cref="GameEvents.PlayerStatSources"/>), and
    /// nothing for a shrine that is unclaimed, spent or gone.</summary>
    public static Dictionary<uint, int> AddStats(Player player, Dictionary<uint, int> stats)
    {
        if (!States.TryGetValue(player, out var state)) return stats;
        foreach (var buff in state.Buffs.Values.Where(b => player.PlayerLife > 0 && b.EndsAt > AreaTime(player)))
            foreach (var (key, value) in buff.Shrine.Stats)
                stats[key] = (int)Math.Clamp((long)stats.GetValueOrDefault(key) + value, int.MinValue, int.MaxValue);
        return stats;
    }

    /// <summary>The area's monster level: an open map's own level for this area, else the WorldAreas level.</summary>
    public static byte AreaLevel(Player player)
    {
        int level = ServerLevels.AreaLevel(player.Layout.Id);
        if (MapRunOf(player) is { Area.Level: > 0 } openMap)
            level = openMap.Area.Level;
        return (byte)Math.Clamp(level, 1, 100);
    }

}

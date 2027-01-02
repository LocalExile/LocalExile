using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // The area's stationary objects (the stash, a bench, doodads, quest objects) block every player's walk; collision is
    // each player's own, so a player who enters later is given them too (EnterAreaFixtures).
    sealed class AreaFixtures
    {
        public uint Stash, GuildStash, Bench;
        public (int X, int Y) StashAt, GuildStashAt, BenchAt;
        public readonly Dictionary<uint, Func<Player, Task>> Collisions = [];
        public readonly Dictionary<uint, (string Type, string? Model, string? EditorKey, bool Mirrored)> Shapes = [];
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, AreaFixtures> Fixtures = new();
    static AreaFixtures FixturesOf(Player player) => Fixtures.GetValue(player.Area, Recover);

    // A hot reload empties this table while the area and its objects live on: a player entering the hideout again was
    // sent its stash but could not open it. The stash and the guild stash are found again among the area's objects.
    static AreaFixtures Recover(GameArea area)
    {
        var fixtures = new AreaFixtures();
        uint stashType = InstanceEntities.ObjectTypeHash(StashObject.MetadataPath);
        uint guildType = InstanceEntities.ObjectTypeHash(StashObject.GuildMetadataPath);
        uint benchType = InstanceEntities.ObjectTypeHash(HideoutCatalog.CraftingBenchType);
        HashSet<uint> types = [stashType, guildType, benchType];
        foreach (var (id, type, _) in area.Objects.SnapshotCreates())
        {
            if (area.Objects.StaticPosition(id, types) is not { } at) continue;
            if (type == stashType && fixtures.Stash == 0) (fixtures.Stash, fixtures.StashAt) = (id, at);
            else if (type == guildType && fixtures.GuildStash == 0) (fixtures.GuildStash, fixtures.GuildStashAt) = (id, at);
            else if (type == benchType && fixtures.Bench == 0) (fixtures.Bench, fixtures.BenchAt) = (id, at);
        }
        return fixtures;
    }

    /// <summary>An area object's collision: every player in the area now, and each one who enters later.</summary>
    public static async Task RegisterStationaryCollision(Player player, uint id, string type, int x, int y,
        float rotation, string? editorKey = null, string? model = null) =>
        await RegisterStationaryCollision(player, id, type, x, y, rotation, editorKey, model, mirrored: false);

    public static async Task RegisterStationaryCollision(Player player, uint id, string type, int x, int y,
        float rotation, string? editorKey, string? model, bool mirrored)
    {
        // Rasterize once and share the immutable HullMask across all current and late-joining viewers
        // so AreaMovement.SameBlockers matches by reference instead of rebuilding co-op BlockerSets.
        var sharedHull = StationaryCollision.ResolveHull(type, x, y, rotation, model, mirrored: mirrored);
        Task Register(Player p) => RegisterPlayerCollisionCore(p, id, type, x, y, rotation, editorKey, model, mirrored, sharedHull);
        // An object of a player's own view blocks only them.
        if (Program.ViewOf.Value is { } viewer) { await Register(viewer); return; }
        var fixtures = FixturesOf(player);
        lock (fixtures)
        {
            fixtures.Collisions[id] = Register;
            fixtures.Shapes[id] = (type, model, editorKey, mirrored);
        }
        foreach (var p in player.Frames.Players().Where(p => !p.Closed && !p.LeavingArea).Append(player).Distinct()) await Register(p);
    }

    internal static bool HasSharedStationaryCollision(Player player, uint id)
    {
        var fixtures = FixturesOf(player);
        lock (fixtures) return fixtures.Shapes.ContainsKey(id);
    }

    public static void ForgetStationaryCollision(Player player, uint id) =>
        ForgetStationaryCollision(player.Area, id);

    public static void ForgetStationaryCollision(GameArea area, uint id)
    {
        if (!Fixtures.TryGetValue(area, out var fixtures)) return;
        lock (fixtures)
        {
            fixtures.Collisions.Remove(id);
            fixtures.Shapes.Remove(id);
        }
    }

    /// <summary>Updates a moved or rotated stationary object's collision (including re-rasterizing its rotated HullMask)
    /// for every current viewer and for late joiners. Returns true when a stationary profile updated the object.</summary>
    public static async Task<bool> MoveStationaryCollision(Player player, uint id, int x, int y, float rotation,
        bool mirrored, string? fallbackType = null, string? fallbackModel = null, string? fallbackEditorKey = null)
    {
        var fixtures = FixturesOf(player);
        (string Type, string? Model, string? EditorKey, bool Mirrored) known;
        bool hasKnown;
        lock (fixtures) hasKnown = fixtures.Shapes.TryGetValue(id, out known);
        if (hasKnown)
        {
            await RegisterStationaryCollision(player, id, known.Type, x, y, rotation,
                known.EditorKey ?? fallbackEditorKey, known.Model ?? fallbackModel, mirrored);
            return true;
        }
        if (fallbackType is null) return false;
        // Per-view object (e.g. a player's private hideout map device): update only viewers whose view owns id,
        // without adding a private object id to the shared area fixtures. Rasterize once so shared instances match.
        var sharedHull = StationaryCollision.ResolveHull(fallbackType, x, y, rotation, fallbackModel, mirrored: mirrored);
        bool any = false;
        foreach (var member in player.Frames.Players().Where(p => !p.Closed && !p.LeavingArea).Append(player).Distinct())
        {
            bool owns;
            lock (member.HideoutDoodads) owns = member.HideoutDoodads.ContainsKey(id);
            if (!owns && !member.HideoutEditor.TryGet(id, out _)) continue;
            await RegisterPlayerCollisionCore(member, id, fallbackType, x, y, rotation, fallbackEditorKey, fallbackModel, mirrored, sharedHull);
            any = true;
        }
        return any;
    }

    /// <summary>A player enters: the area's stash, guild stash and bench are theirs to open, and its objects block them.</summary>
    public static async Task EnterAreaFixtures(Player player)
    {
        AttachFrostWallBlockers(player);
        var fixtures = FixturesOf(player);
        if (fixtures.Stash != 0) (player.StashObject, player.StashAt) = (fixtures.Stash, fixtures.StashAt);
        if (fixtures.GuildStash != 0) (player.GuildStashObject, player.GuildStashAt) = (fixtures.GuildStash, fixtures.GuildStashAt);
        if (fixtures.Bench != 0) (player.CraftingBenchObject, player.CraftingBenchAt) = (fixtures.Bench, fixtures.BenchAt);
        KeyValuePair<uint, Func<Player, Task>>[] collisions;
        lock (fixtures) collisions = [.. fixtures.Collisions];
        foreach (var (id, register) in collisions)
        {
            if (player.Area.Objects.Has(id)) await register(player);
            else lock (fixtures)
            {
                if (fixtures.Collisions.TryGetValue(id, out var current) && ReferenceEquals(current, register))
                {
                    fixtures.Collisions.Remove(id);
                    fixtures.Shapes.Remove(id);
                }
            }
        }
    }

    /// <summary>The area's stash, guild stash or bench (what EnterAreaFixtures gives a later player).</summary>
    public static void SetAreaStash(Player player, uint id, (int X, int Y) at) { var f = FixturesOf(player); (f.Stash, f.StashAt) = (id, at); }
    public static void SetAreaGuildStash(Player player, uint id, (int X, int Y) at) { var f = FixturesOf(player); (f.GuildStash, f.GuildStashAt) = (id, at); }
    public static void SetAreaBench(Player player, uint id, (int X, int Y) at) { var f = FixturesOf(player); (f.Bench, f.BenchAt) = (id, at); }

    /// <summary>One player's collision with a stationary object (an NPC of their quest view, or an area object's share).</summary>
    public static async Task RegisterPlayerCollision(Player player, uint id, string type, int x, int y,
        float rotation, string? editorKey = null, string? model = null) =>
        await RegisterPlayerCollision(player, id, type, x, y, rotation, editorKey, model, mirrored: false);

    public static async Task RegisterPlayerCollision(Player player, uint id, string type, int x, int y,
        float rotation, string? editorKey, string? model, bool mirrored) =>
        await RegisterPlayerCollisionCore(player, id, type, x, y, rotation, editorKey, model, mirrored,
            StationaryCollision.ResolveHull(type, x, y, rotation, model, mirrored: mirrored));

    public static Task RegisterPlayerCollisionCore(Player player, uint id, string type, int x, int y,
        float rotation, string? editorKey, string? model, bool mirrored, GameServer.Core.World.HullMask? hullMask)
    {
        var (size, hullRadius) = StationaryCollision.Resolve(type, model);
        var profile = StationaryCollision.For(type);
        // 0x141e65ae0 + 0x141e87180: a type with any block_/unblock_ flag blocks iff all populated flags hold,
        // and blocks phasing walks too. Plain Positioned bodies without flags or static hulls are passed while phasing.
        int? blockLeague = StationaryCollision.BlockingFlag(profile);
        int? unblockLeague = StationaryCollision.UnblockingFlag(profile);
        string? blockQuest = profile.BlockingQuestFlag;
        string? unblockQuest = profile.UnblockingQuestFlag;
        bool hasFlag = profile.HasFlagCondition;
        Func<bool>? blocks = hasFlag
            ? () =>
            {
                bool leagueOk;
                lock (player.Character.LeagueQuestFlags)
                    leagueOk = (blockLeague is not int bl || player.Character.LeagueQuestFlags.Contains(bl))
                        && (unblockLeague is not int ul || !player.Character.LeagueQuestFlags.Contains(ul));
                return leagueOk
                    && (blockQuest is null || ClientHasQuestFlag(player, blockQuest))
                    && (unblockQuest is null || !ClientHasQuestFlag(player, unblockQuest));
            }
            : null;
        bool hasStaticHull = hullMask is not null || hullRadius is not null;
        if (hullMask is not null)
        {
            int bodySize = profile.Blocking ? Math.Max(0, profile.Size - 1) : -1;
            int editorSize = profile.Blocking ? Math.Max(0, profile.Size - 1) : 0;
            player.SetObjectBlocker(id, x, y, bodySize, QuestObjectTypes.Find(type)?.ActorOrChest == true,
                collisionRadius: null, blocks, phased: !hasFlag && !hasStaticHull, hull: hullMask);
            Console.WriteLine($"[gateway] stationary collision 0x{id:x} {type} at ({x},{y}) rot {rotation:0.###}: size {bodySize}, hull mask {hullMask.Width}x{hullMask.Height} (ext {hullMask.MaxExtent})");
            if (editorKey is not null) player.HideoutEditor.Register(id, editorKey, x, y, rotation, editorSize, null);
        }
        else if (size >= 0)
        {
            player.SetObjectBlocker(id, x, y, size, QuestObjectTypes.Find(type)?.ActorOrChest == true, hullRadius,
                blocks, phased: !hasFlag && !hasStaticHull);
            Console.WriteLine($"[gateway] stationary collision 0x{id:x} {type} at ({x},{y}): size {size}, hull {hullRadius?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}");
            if (editorKey is not null) player.HideoutEditor.Register(id, editorKey, x, y, rotation, size, hullRadius);
        }
        else
        {
            player.RemoveBlocker(id);
            Console.WriteLine($"[gateway] stationary collision 0x{id:x} {type} at ({x},{y}): size {size}, hull none");
            if (editorKey is not null) player.HideoutEditor.Register(id, editorKey, x, y, rotation, size, null);
        }
        return Task.CompletedTask;
    }
}

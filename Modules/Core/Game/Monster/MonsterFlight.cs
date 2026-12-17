using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static bool IsLiveAreaViewer(Player player, GameArea area, InstanceState? instance) =>
        !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance) && ReferenceEquals(player.Area, area);

    // A shared monster, minion or companion the area runs is never private to an ambient quest view.
    internal static bool IsSharedMonsterEntity(GameArea area, InstanceState? instance, uint objectId)
    {
        if (area.Monsters.ContainsKey(objectId) || area.DormantMonsters.ContainsKey(objectId)) return true;
        if (instance?.World.MonsterOrigins.ContainsKey(objectId) == true) return true;
        if (instance is not null)
            foreach (var peer in instance.PlayersSnapshot)
                if (peer.MinionOrigins.ContainsKey(objectId)) return true;
        return false;
    }

    // Direct recipients need separate writes. A shared frame needs only one successful admission.
    static async Task<bool> SendMonsterUpdate(Player preferred, GameArea area, InstanceState? instance, uint objectId,
        Func<Player, Task<bool>> send, bool requireAll = false)
    {
        // A private quest callback can still change an instance-wide monster's replay.
        if (Program.ViewOf.Value is { } saved && IsSharedMonsterEntity(area, instance, objectId))
        {
            Program.ViewOf.Value = null;
            try { return await SendMonsterUpdate(preferred, area, instance, objectId, send, requireAll); }
            finally { Program.ViewOf.Value = saved; }
        }
        if (Program.ViewOf.Value is { } ambient)
        {
            // An owner that left no longer receives a private view: shared sends fall back to live peers.
            if (IsLiveAreaViewer(ambient, area, instance)) return await send(ambient);
        }
        else if (area.Delta.ViewerOf(objectId, preferred) is { } owner)
            return IsLiveAreaViewer(owner, area, instance) && await send(owner);

        var peers = instance?.PlayersSnapshot ?? [];
        bool admitted = false, shared = false, incomplete = false;
        Exception? failure = null;
        InvalidOperationException? rejected = null;
        for (int i = -1; i < peers.Length; i++)
        {
            var viewer = i < 0 ? preferred : peers[i];
            if (i >= 0 && viewer == preferred || !IsLiveAreaViewer(viewer, area, instance)) continue;
            bool framed = InAreaFrame(viewer);
            if (framed && shared) continue;
            try
            {
                if (!await send(viewer))
                {
                    if (!framed && IsLiveAreaViewer(viewer, area, instance)) incomplete = true;
                    continue;
                }
                admitted = true;
                shared |= framed;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                if (IsLiveAreaViewer(viewer, area, instance)) failure ??= ex;
            }
            catch (InvalidOperationException ex)
            {
                // Finish independent admissions before the caller rolls back the published copies.
                rejected ??= ex;
            }
        }
        if (rejected is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(rejected);
        if ((!admitted || requireAll) && failure is not null) throw failure;
        return admitted && !(requireAll && incomplete);
    }

    /// <summary>Resolves a live player still attached to <paramref name="area"/> (preferring <paramref name="preferred"/>,
    /// falling back to any active co-op peer in <paramref name="instance"/>).</summary>
    static Player? ResolveLiveAreaViewer(Player preferred, GameArea area, InstanceState? instance)
    {
        if (IsLiveAreaViewer(preferred, area, instance))
            return preferred;
        if (instance is not null)
        {
            foreach (var peer in instance.PlayersSnapshot)
                if (IsLiveAreaViewer(peer, area, instance))
                    return peer;
        }
        return null;
    }

    /// <summary>
    /// Switches a spawned monster's native <c>.act</c> stance byte (e.g. <c>0</c> = ground/Run, <c>1</c>+ = Hover/Fly/Enrage)
    /// and broadcasts S→C <c>0x1b5</c> to players in the area while keeping <c>MonsterOrigins</c> in sync for late joiners.
    /// No-op when the monster already holds <paramref name="stance"/>.
    /// </summary>
    public static Task SetMonsterStanceAsync(Player player, uint id, SpawnedMonster monster, byte stance,
        string? actionKey = null, string? log = null) =>
        ChangeFlightAsync(player, id, monster, null, stance, false, null, null, actionKey, log);

    /// <summary>
    /// Updates a spawned monster's fixed world-Z elevation (<c>null</c> restores terrain-following) and broadcasts
    /// S→C <c>0x1b7</c> to players in the area while keeping <c>MonsterOrigins</c> in sync for late joiners.
    /// World Z increases downward. Subtract the desired height from terrain Z to lift the monster.
    /// No-op when unchanged.
    /// </summary>
    public static Task SetMonsterElevationAsync(Player player, uint id, SpawnedMonster monster, float? worldZ,
        string? log = null) =>
        ChangeFlightAsync(player, id, monster, null, null, true, worldZ, null, null, log);

    /// <summary>
    /// World Z increases downward. An elevation above terrain has a smaller Z value.
    /// Transitions a spawned monster into or out of an airborne/hovering combat phase: updates
    /// <see cref="SpawnedMonster.IsAirborne"/>, <see cref="SpawnedMonster.MeleeUntargetable"/>, optional
    /// <see cref="SpawnedMonster.CustomStanceActionKey"/>, and broadcasts any stance (<c>0x1b5</c>) and elevation
    /// (<c>0x1b7</c>) changes to the area (with co-op peer fallback if the initiating player leaves mid-transition).
    /// </summary>
    public static Task SetMonsterAirborneAsync(Player player, uint id, SpawnedMonster monster, bool airborne,
        byte? stance = null, float? worldZ = null, bool? meleeUntargetable = null, string? actionKey = null, string? log = null) =>
        ChangeFlightAsync(player, id, monster, airborne, stance, !airborne || worldZ.HasValue, worldZ,
            meleeUntargetable, actionKey, log);

    /// <summary>Whether <paramref name="attack"/> is a ground melee attack (no spell, secondary, ranged or projectile
    /// payload). Central predicate for reach checks and contact attribution.</summary>
    public static bool MonsterAttackIsMelee(MonsterAttack attack) =>
        !attack.Spell && !attack.Secondary && !attack.Ranged && attack.Projectile is null;

    /// <summary>Whether <paramref name="attack"/> can reach <paramref name="target"/>: any melee-reachable target, or a
    /// non-melee attack (spell, secondary, ranged, projectile or an area explosion).</summary>
    public static bool MonsterAttackCanReach(SpawnedMonster target, MonsterAttack attack) =>
        MonsterFlight.IsMeleeReachable(target) || !MonsterAttackIsMelee(attack) || attack.AreaRadius > 0;

    /// <summary>Builds a height-preserving S→C <c>0x1b7</c> position correction for a monster, keeping any fixed
    /// elevation. Encounter scripts that teleport a monster able to be elevated must use this helper instead of raw
    /// <see cref="InstanceProtocol.Teleport"/> with <see cref="InstanceProtocol.FollowTerrainZ"/>; remaining content
    /// encounter exceptions (for example Dominus, King in the Mists, Doedre, Maligaro, Sirus and Kitava scripts)
    /// are known limits until swept.</summary>
    public static byte[] MonsterPositionCorrection(uint id, SpawnedMonster monster, (int X, int Y) at, uint orderKey = 0, float groundZ = InstanceProtocol.FollowTerrainZ)
    {
        ArgumentNullException.ThrowIfNull(monster);
        if (!float.IsFinite(groundZ)) throw new ArgumentOutOfRangeException(nameof(groundZ), groundZ, "Ground Z must be finite.");
        float? elevation;
        lock (monster.FlightGate) elevation = monster.FixedElevationZ;
        var height = MonsterFlight.ToFixedHeight(elevation);
        return InstanceProtocol.Teleport(id, at.X, at.Y, height is { } h ? (uint)h.I : InstanceProtocol.FollowTerrain,
            height?.F ?? groundZ, orderKey, 0);
    }

    sealed class FlightOutput
    {
        // A pending elevation follows the monster, even if it walks before admission.
        public long Version;
        public bool StancePending;
        public bool ElevationPending;
    }

    static readonly RuleTable<SpawnedMonster.AreaBinding, FlightOutput> FlightOutputs = new();

    static async Task ChangeFlightAsync(Player player, uint id, SpawnedMonster monster, bool? airborne,
        byte? stance, bool changeHeight, float? worldZ, bool? meleeUntargetable, string? actionKey, string? log)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        if (worldZ is float z && !float.IsFinite(z)) throw new ArgumentOutOfRangeException(nameof(worldZ));
        var area = player.Area;
        var instance = player.Instance;
        if (monster.Binding is not { } binding || binding.Area != area || binding.Id != id) return;
        if (area.Driven && !area.Owned) await player.Frames.Run(Commit);
        else await Commit();

        async Task Commit()
        {
            FlightOutput output;
            long version;
            bool stancePending;
            bool elevationPending;
            lock (monster.FlightGate)
            {
                if (monster.Binding != binding || !IsLiveAreaViewer(player, area, instance) || !MonsterFlight.IsCurrent(player, id, monster)) return;
                output = FlightOutputs.GetOrCreateValue(binding);
                if (changeHeight && MonsterFlight.TrySetElevation(player, id, monster, worldZ, out _, AreaTime(player)))
                    output.ElevationPending = true;
                if (stance is byte next && MonsterFlight.TrySetStance(player, id, monster, next, out _, actionKey))
                    output.StancePending = true;
                if (airborne is bool flying)
                {
                    monster.IsAirborne = flying;
                    monster.MeleeUntargetable = meleeUntargetable ?? flying;
                    if (actionKey is not null || !flying) monster.CustomStanceActionKey = actionKey;
                }
                version = ++output.Version;
                stancePending = output.StancePending;
                elevationPending = output.ElevationPending;
            }
            try
            {
                if (stancePending) await Publish(isStance: true);
            }
            finally
            {
                // A failed stance write must not strand healthy viewers at the old height.
                if (elevationPending) await Publish(isStance: false);
            }

            async Task Publish(bool isStance)
            {
                bool sent = await SendMonsterUpdate(player, area, instance, id, viewer =>
                {
                    bool Current() => Volatile.Read(ref output.Version) == version && IsLiveAreaViewer(viewer, area, instance)
                        && monster.Binding == binding && MonsterFlight.IsCurrent(viewer, id, monster);
                    byte[]? Record()
                    {
                        lock (monster.FlightGate)
                        {
                            if (!Current()) return null;
                            return isStance
                                ? InstanceProtocol.SetStance(id, monster.ActorStance, InstanceProtocol.WorldOrderKey(id), 0xa001)
                                : MonsterPositionCorrection(id, monster,
                                monster.Walk.Position(AreaTime(viewer)), InstanceProtocol.WorldOrderKey(id));
                        }
                    }
                    return SendWorldRecord(viewer, id, Record, log, Current);
                }, requireAll: true);
                if (!sent) return;
                lock (monster.FlightGate)
                {
                    if (output.Version != version) return;
                    if (isStance) output.StancePending = false;
                    else output.ElevationPending = false;
                }
            }
        }
    }
}

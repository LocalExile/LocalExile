using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int MaxSeveredPropsPerArea = 256;

    sealed class PartRuntimeState
    {
        public GameArea? Area;
        public InstanceState? Instance;
        public string? StatKey;
        public long? StatVersion;
        public string? StateFlag;
        public int StatePreviousValue;
        public int StateBrokenValue;
        public long StateSequence;
    }

    readonly record struct SeveredProp(AreaTimer? Timer, List<WeakReference<Player>>? Direct, WeakReference<Player>? Owner,
        WeakReference<MonsterPartRuntime>? Part);

    sealed class AreaSeveredProps
    {
        public readonly Lock Gate = new();
        public readonly OrderedDictionary<uint, SeveredProp> Props = [];
    }

    static volatile bool retiringPartProps;
    static readonly RuleTable<GameArea, AreaSeveredProps> SeveredPartProps = new();
    static readonly RuleTable<MonsterPartRuntime, GameArea> PartPropAreas = new();
    static readonly RuleTable<MonsterPartRuntime, PartRuntimeState> PartRuntimeStates = new();
    static readonly RuleTable<SpawnedMonster, object> PartTrackedMonsters = new();
    static readonly object PartTrackedMarker = new();
    static long partStateSequence;

    static PartRuntimeState StateOf(MonsterPartRuntime part) => PartRuntimeStates.GetOrCreateValue(part);
    static void TrackPartMonster(SpawnedMonster monster) => PartTrackedMonsters.AddOrUpdate(monster, PartTrackedMarker);

    internal readonly record struct MonsterPartHitCapture(
        MonsterPartState Parts, long Generation, SpawnedMonster.AreaBinding Binding, GameArea Area,
        InstanceState? Instance, uint MonsterId);

    /// <summary>Attaches a multi-part hitbox/break state to <paramref name="monster"/>. Any previous part state, bound
    /// intact visuals, break stat sources, severed props and part-written state-machine flags are restored before the
    /// replacement state is installed.</summary>
    public static MonsterPartState AttachMonsterParts(SpawnedMonster monster, IEnumerable<MonsterPartDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(monster);
        var state = new MonsterPartState(definitions);
        ResetMonsterParts(monster);
        monster.Parts = state;
        TrackPartMonster(monster);
        return state;
    }

    /// <summary>On the owning frame, reset counters and broken flags, restore part-written state-machine flags,
    /// remove the break modifiers, retire bound intact visuals and severed props, and discard pending hit dispatches.
    /// Must run in the area's frame when the area is driven (<see cref="GameArea.Driven"/>).</summary>
    public static void ResetMonsterParts(SpawnedMonster monster)
    {
        ArgumentNullException.ThrowIfNull(monster);
        var activeArea = monster.ActiveArea;
        if (activeArea is { Driven: true, Owned: false })
            throw new InvalidOperationException("ResetMonsterParts must run in the area's frame.");
        activeArea?.AssertOwner();
        if (monster.Parts is not { } parts)
        {
            PartTrackedMonsters.Remove(monster);
            return;
        }

        GameArea? area = activeArea;
        InstanceState? instance = null;
        foreach (var part in parts.All)
            if (PartRuntimeStates.TryGetValue(part, out var stored))
            {
                area ??= stored.Area;
                instance ??= stored.Instance;
            }
        if (area is not null && instance is null)
            (_, instance) = ResolveAreaContext(area, null);
        if (instance is null)
            foreach (var part in parts.All)
                if (PartRuntimeStates.TryGetValue(part, out var stored) && stored.Instance is { } storedInstance)
                {
                    instance = storedInstance;
                    break;
                }
        var (viewer, resolvedInstance) = ResolveAreaContext(area, instance);
        instance ??= resolvedInstance;

        List<(GameArea Area, uint Id)>? retireProps = null;
        List<(GameArea Area, uint Id)>? retireVisuals = null;
        List<(string Flag, int Previous, int Broken, long Sequence)>? restores = null;
        byte[]? statePacket = null;
        lock (parts)
        {
            foreach (var part in parts.All)
            {
                if (PartRuntimeStates.TryGetValue(part, out var stored))
                {
                    if (stored.StatKey is { } key && stored.StatVersion is long version)
                        monster.RemoveTemporaryStatsIfVersion(key, version);
                    if (stored.StateFlag is { } flag)
                        (restores ??= []).Add((flag, stored.StatePreviousValue, stored.StateBrokenValue, stored.StateSequence));
                    area ??= stored.Area;
                    instance ??= stored.Instance;
                    PartRuntimeStates.Remove(part);
                }
                if (area is not null && part.TakeAttachedVisual(area) is uint attachedId)
                    (retireVisuals ??= []).Add((area, attachedId));
                uint? propId = null;
                GameArea? propArea = null;
                lock (part)
                {
                    if (part.SeveredPropObjectId is uint id)
                    {
                        propId = id;
                        if (!PartPropAreas.TryGetValue(part, out propArea)) propArea = area;
                        PartPropAreas.Remove(part);
                        part.SeveredPropObjectId = null;
                    }
                }
                if (propId is uint retireId && propArea is not null)
                    (retireProps ??= []).Add((propArea, retireId));
            }
            parts.Reset();
            if (restores is not null)
            {
                restores.Sort(static (a, b) => b.Sequence.CompareTo(a.Sequence));
                var id = monster.ObjectId;
                foreach (var restore in restores)
                {
                    if (monster.States?.TryGet(restore.Flag, out int current) != true || current != restore.Broken)
                        continue;
                    if (TrySetPartState(monster, area, instance, viewer, id, restore.Flag, restore.Previous, out var packet)
                        && packet is not null)
                        statePacket = packet;
                }
            }
        }
        if (retireVisuals is not null)
            foreach (var (retireArea, id) in retireVisuals) RetirePartObject(retireArea, id);
        if (retireProps is not null)
            foreach (var (retireArea, id) in retireProps) RetirePartProp(retireArea, id);
        PartTrackedMonsters.Remove(monster);
        if (statePacket is not null && viewer is not null && area is not null
            && area.Monsters.GetValueOrDefault(monster.ObjectId) == monster && IsLiveAreaViewer(viewer, area, instance))
            _ = SendWorldRecord(viewer, monster.ObjectId, statePacket,
                $"0x02bc monster 0x{monster.ObjectId:x} part reset state");
    }

    static (Player? Viewer, InstanceState? Instance) ResolveAreaContext(GameArea? area, InstanceState? instance)
    {
        if (area is null) return (null, instance);
        foreach (var (liveArea, view) in AreaFrames.LiveAreas())
            if (ReferenceEquals(liveArea, area))
            {
                var liveInstance = instance ?? view.Instance;
                return (ResolveLiveAreaViewer(view, area, liveInstance), liveInstance);
            }
        if (instance is not null)
        {
            foreach (var peer in instance.PlayersSnapshot)
                if (IsLiveAreaViewer(peer, area, instance)) return (peer, instance);
            return (null, instance);
        }
        foreach (var candidate in Program.Instances.Snapshot())
            if (ReferenceEquals(candidate.World.Frames.Area, area))
            {
                foreach (var peer in candidate.PlayersSnapshot)
                    if (IsLiveAreaViewer(peer, area, candidate)) return (peer, candidate);
                return (null, candidate);
            }
        return (null, null);
    }

    static bool TrySetPartState(SpawnedMonster monster, GameArea? area, InstanceState? instance, Player? viewer,
        uint id, string flag, int value, out byte[]? packet)
    {
        if (area is not null && area.Monsters.GetValueOrDefault(id) == monster
            && MonsterStateMachine.TrySet(instance, viewer, id, monster, flag, value, out packet)) return true;
        // The monster may have been removed between the presence check and the mutation (or already absent).
        return MonsterStateMachine.TrySetCommitted(instance, viewer, id, monster, flag, value, out packet);
    }

    static bool TryDetachPartProp(GameArea area, uint id, out SeveredProp prop)
    {
        prop = default;
        if (!SeveredPartProps.TryGetValue(area, out var table)) return false;
        lock (table.Gate)
            if (!table.Props.Remove(id, out prop)) return false;
        prop.Timer?.Cancel();
        ClearPartPropLink(id, prop);
        return true;
    }

    static void ClearPartPropLink(uint id, in SeveredProp prop)
    {
        if (prop.Part is not { } weak || !weak.TryGetTarget(out var part)) return;
        lock (part)
        {
            if (part.SeveredPropObjectId == id)
            {
                PartPropAreas.Remove(part);
                part.SeveredPropObjectId = null;
            }
        }
    }

    static void RetirePartProp(GameArea area, uint id)
    {
        if (TryDetachPartProp(area, id, out var prop))
            RetirePartObject(area, id, prop.Direct, prop.Owner);
    }

    /// <summary>
    /// Applies explicit hit-attributed damage to a named part on <paramref name="monster"/>, firing part hooks,
    /// applying <see cref="MonsterPartDefinition.BreakStats"/>, updating any <c>StateMachine</c> flag, restoring any
    /// intact visual and spawning a severed-part world prop if configured.
    /// </summary>
    public static async Task<MonsterPartHitResult?> DamageMonsterPartAsync(Player player, uint monsterId,
        SpawnedMonster monster, string partId, int damage)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        var area = player.Area;
        var instance = player.Instance;
        if (monster.Binding is not { } binding || binding.Area != area || binding.Id != monsterId) return null;
        if (monster.Parts is not { } parts) return null;
        long generation;
        lock (parts) generation = parts.Generation;
        if (area.Driven && !area.Owned) return await player.Frames.Run(Apply);
        return await Apply();

        async Task<MonsterPartHitResult?> Apply()
        {
            if (retiringPartProps || damage <= 0 || !IsLiveAreaViewer(player, area, instance)) return null;
            MonsterPartHitResult hit;
            var capture = new MonsterPartHitCapture(parts, generation, binding, area, instance, monsterId);
            double now = AreaTime(player);
            float facing;
            using (ProjectileMutation(player, advance: false))
            lock (parts)
            {
                if (monster.Binding != binding || !MonsterFlight.IsCurrent(player, monsterId, monster) || monster.Parts != parts
                    || parts.Generation != generation || !parts.TryApplyDamage(partId, damage, out hit)) return null;
                facing = PartFacing(monster, now);
                if (hit.JustBroke) TrackPartMonster(monster);
                ApplyPartBreakStats(monster, hit, area, instance);
            }
            await DispatchPartHits(player, capture, monster, facing, [hit], monster.Walk.Position(now), now);
            return hit;
        }
    }

    /// <summary>
    /// Spawns a severed-part world prop (<see cref="EffectObject"/>) at <paramref name="at"/> and tracks it for
    /// bounded area cleanup and module-unload teardown. Returns the allocated object id, or <c>0</c> if creation
    /// could not be broadcast.
    /// <para><paramref name="rotation"/> uses the native <c>Positioned</c> rotation convention
    /// <c>atan2(dx, -dy)</c>: 0 faces north (−Y), +π/2 faces east (+X).</para>
    /// </summary>
    public static async Task<uint> SpawnSeveredPartPropAsync(Player player, (int X, int Y) at, string aoPath,
        float scale = 1f, float rotation = 0f, double? lifetimeSeconds = null, string? log = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        var area = player.Area;
        var instance = player.Instance;
        if (area.Driven && !area.Owned)
            return await player.Frames.Run(async () =>
            {
                var liveArea = player.Area;
                var liveInstance = player.Instance;
                if (!IsLiveAreaViewer(player, liveArea, liveInstance)) return 0u;
                return await SpawnPartProp(player, liveArea, liveInstance, at, aoPath, scale, rotation, lifetimeSeconds,
                    log, null, null, requireLiveViewer: true);
            });
        return await SpawnPartProp(player, area, instance, at, aoPath, scale, rotation, lifetimeSeconds, log, null, null,
            requireLiveViewer: true);
    }

    static async Task<uint> SpawnPartProp(Player preferred, GameArea area, InstanceState? instance, (int X, int Y) at,
        string aoPath, float scale, float rotation, double? lifetimeSeconds, string? log, Func<bool>? current,
        MonsterPartRuntime? ownerPart, bool requireLiveViewer)
    {
        ArgumentNullException.ThrowIfNull(preferred);
        if (string.IsNullOrWhiteSpace(aoPath))
            throw new ArgumentException("Severed prop .ao path must be non-empty.", nameof(aoPath));
        if (aoPath.Length > MonsterPartDefinition.MaxPropPathLength)
            throw new ArgumentOutOfRangeException(nameof(aoPath), "Prop path exceeds the create packet limit.");
        if (aoPath.Any(char.IsControl))
            throw new ArgumentException("Severed prop .ao path cannot contain control characters.", nameof(aoPath));
        if (!float.IsFinite(scale) || scale <= 0f || scale > 100f)
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Scale must be finite and in (0, 100].");
        if (!float.IsFinite(rotation))
            throw new ArgumentOutOfRangeException(nameof(rotation), rotation, "Rotation must be finite.");
        if (lifetimeSeconds is double life && (!double.IsFinite(life) || life <= 0d || life > 86_400d))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), lifetimeSeconds, "Lifetime must be finite and in (0, 86400].");

        if (retiringPartProps || (area.Driven && !area.Owned)) return 0;
        if (requireLiveViewer && !IsLiveAreaViewer(preferred, area, instance)) return 0;
        var liveViewer = ResolveLiveAreaViewer(preferred, area, instance);

        uint id = instance?.World.TakeObjectId() ?? preferred.TakeObjectId();
        var obj = new EffectObject(at.X, at.Y, aoPath)
        {
            Scale = scale,
            Rotation = rotation,
            Flags0 = EffectObject.FixedRotation,
            Awake = true,
        };
        byte[] blob = obj.Blob();
        uint type = InstanceEntities.ObjectTypeHash(EffectObject.TypePath);
        byte[] CreateBytes() => InstanceEntities.CreateObject(id, type, blob);
        var table = SeveredPartProps.GetOrCreateValue(area);
        List<WeakReference<Player>>? direct = null;
        WeakReference<Player>? owner = Program.ViewOf.Value is { } scope && IsLiveAreaViewer(scope, area, instance)
            ? new(scope) : null;
        bool created;
        if (liveViewer is not null)
        {
            try
            {
                created = await SendMonsterUpdate(liveViewer, area, instance, id, async viewer =>
                {
                    bool unframed = !viewer.Connection.WorldOutput.Started && !viewer.Connection.LockstepClient;
                    if (unframed) direct ??= [];
                    bool deferred = false;
                    byte[]? Create()
                    {
                        // A batched copy may only join a prop still registered by another successful send.
                        if (deferred)
                        {
                            lock (table.Gate)
                            {
                                if (!table.Props.ContainsKey(id)) return null;
                                direct!.Add(new(viewer));
                            }
                        }
                        return CreateBytes();
                    }
                    bool sent = await SendWorldCreate(viewer, id, Create,
                        log ?? $"0x02bb severed part prop 0x{id:x} ({aoPath})",
                        still: () => !retiringPartProps && IsLiveAreaViewer(viewer, area, instance) && current?.Invoke() != false,
                        wake: true, awaitBirth: false);
                    deferred = unframed && !sent;
                    if (sent && unframed) direct!.Add(new(viewer));
                    return sent;
                });
            }
            catch
            {
                // A write can fail after its replay record has already been published.
                RetirePartObject(area, id, direct, owner);
                throw;
            }
            if (!created)
            {
                // The last viewer can disconnect after publication but before delivery.
                if (area.Objects.Has(id)) RetirePartObject(area, id, direct, owner);
                return 0;
            }
        }
        else
        {
            if (current?.Invoke() == false) return 0;
            created = area.Objects.RecordSharedCreate(id, CreateBytes(), log ?? $"0x02bb severed part prop 0x{id:x} ({aoPath})");
            if (!created) return 0;
        }

        uint retire = 0;
        SeveredProp cancelled = new(null, direct, owner,
            ownerPart is null ? null : new WeakReference<MonsterPartRuntime>(ownerPart));
        lock (table.Gate)
        {
            // Unload either sees this registration or we retire the late create ourselves.
            if (retiringPartProps) retire = id;
            else
            {
                if (table.Props.Count == MaxSeveredPropsPerArea)
                {
                    (retire, cancelled) = table.Props.GetAt(0);
                    table.Props.RemoveAt(0);
                }
                table.Props.Add(id, new(lifetimeSeconds is double seconds
                    ? SchedulePartExpiry(area, id, seconds) : null, direct, owner,
                    ownerPart is null ? null : new WeakReference<MonsterPartRuntime>(ownerPart)));
            }
        }
        cancelled.Timer?.Cancel();
        if (retire != 0) await RemovePartVisual(preferred, area, instance, retire, cancelled);
        return retire == id ? 0 : id;
    }

    // Area time pauses with the simulation. No player or connection survives in the timer.
    static AreaTimer SchedulePartExpiry(GameArea area, uint id, double seconds) =>
        area.Timers.After(area.Frame, AreaDelayFrames(seconds), _ =>
            RetirePartProp(area, id), source: CombatLifetime);

    /// <summary>Removes a previously spawned severed-part world prop from the area.</summary>
    public static async Task<bool> RemoveSeveredPartPropAsync(Player player, uint propObjectId)
    {
        ArgumentNullException.ThrowIfNull(player);
        var area = player.Area;
        var instance = player.Instance;
        if (area.Driven && !area.Owned)
            return await player.Frames.Run(async () =>
            {
                var liveArea = player.Area;
                var liveInstance = player.Instance;
                if (!IsLiveAreaViewer(player, liveArea, liveInstance)) return false;
                return await Remove(propObjectId, liveArea, liveInstance);
            });
        if (!IsLiveAreaViewer(player, area, instance)) return false;
        return await Remove(propObjectId, area, instance);

        async Task<bool> Remove(uint id, GameArea liveArea, InstanceState? liveInstance)
        {
            if (id == 0 || (liveArea.Driven && !liveArea.Owned) || !TryDetachPartProp(liveArea, id, out var prop)) return false;
            await RemovePartVisual(player, liveArea, liveInstance, id, prop);
            return true;
        }
    }

    internal static void ResetMonsterPartsOnLoad() => retiringPartProps = false;

    internal static void RemoveSeveredPartPropsOnUnload()
    {
        retiringPartProps = true;
        List<SpawnedMonster> tracked = [.. PartTrackedMonsters.Select(entry => entry.Key)];
        foreach (var monster in tracked) CleanupMonsterPartsOnUnload(monster);
        PartTrackedMonsters.Clear();
        foreach (var (area, table) in SeveredPartProps)
        {
            KeyValuePair<uint, SeveredProp>[] entries;
            lock (table.Gate)
            {
                entries = [.. table.Props];
                table.Props.Clear();
            }
            foreach (var (id, prop) in entries)
            {
                prop.Timer?.Cancel();
                ClearPartPropLink(id, prop);
                RetirePartObject(area, id, prop.Direct, prop.Owner);
            }
        }
    }

    static void CleanupMonsterPartsOnUnload(SpawnedMonster monster)
    {
        if (monster.TemporaryStats.Count > 0)
            foreach (string key in monster.TemporaryStats.Keys
                         .Where(key => key.StartsWith(MonsterPartDefinition.BreakStatPrefix, StringComparison.Ordinal)).ToArray())
                monster.RemoveTemporaryStats(key);
        if (monster.Parts is not { } parts) return;
        GameArea? area = monster.ActiveArea;
        InstanceState? instance = null;
        foreach (var part in parts.All)
            if (PartRuntimeStates.TryGetValue(part, out var stored))
            {
                area ??= stored.Area;
                instance ??= stored.Instance;
            }
        List<(GameArea Area, uint Id)>? retireProps = null;
        List<(GameArea Area, uint Id)>? retireVisuals = null;
        List<(string Flag, int Previous, int Broken, long Sequence)>? restores = null;
        lock (parts)
        {
            foreach (var part in parts.All)
            {
                if (PartRuntimeStates.TryGetValue(part, out var stored))
                {
                    if (stored.StatKey is { } key && stored.StatVersion is long version)
                        monster.RemoveTemporaryStatsIfVersion(key, version);
                    if (stored.StateFlag is { } flag)
                        (restores ??= []).Add((flag, stored.StatePreviousValue, stored.StateBrokenValue, stored.StateSequence));
                    area ??= stored.Area;
                    instance ??= stored.Instance;
                    PartRuntimeStates.Remove(part);
                }
                if (area is not null && part.TakeAttachedVisual(area) is uint attachedId)
                    (retireVisuals ??= []).Add((area, attachedId));
                uint? propId = null;
                GameArea? propArea = null;
                lock (part)
                {
                    if (part.SeveredPropObjectId is uint id)
                    {
                        propId = id;
                        if (!PartPropAreas.TryGetValue(part, out propArea)) propArea = area;
                        PartPropAreas.Remove(part);
                        part.SeveredPropObjectId = null;
                    }
                }
                if (propId is uint retireId && propArea is not null)
                    (retireProps ??= []).Add((propArea, retireId));
            }
            parts.Reset();
            if (restores is not null)
            {
                restores.Sort(static (a, b) => b.Sequence.CompareTo(a.Sequence));
                uint id = monster.ObjectId;
                foreach (var restore in restores)
                {
                    if (monster.States?.TryGet(restore.Flag, out int current) != true || current != restore.Broken)
                        continue;
                    TrySetPartState(monster, area, instance, null, id, restore.Flag, restore.Previous, out _);
                }
            }
        }
        if (retireVisuals is not null)
            foreach (var (retireArea, id) in retireVisuals) RetirePartObject(retireArea, id);
        if (retireProps is not null)
            foreach (var (retireArea, id) in retireProps) RetirePartProp(retireArea, id);
    }

    internal static MonsterPartHitCapture? CaptureMonsterPartHit(Player player, SpawnedMonster monster)
    {
        if (monster.Parts is not { } parts || monster.Binding is not { } binding
            || binding.Area != player.Area || binding.Id != monster.ObjectId
            || player.Area.Monsters.GetValueOrDefault(monster.ObjectId) != monster) return null;
        long generation;
        lock (parts) generation = parts.Generation;
        return new(parts, generation, binding, player.Area, player.Instance, monster.ObjectId);
    }

    static bool PartCaptureCurrent(SpawnedMonster monster, in MonsterPartHitCapture capture, bool allowRemoved)
    {
        if (monster.ObjectId != capture.MonsterId || monster.Parts != capture.Parts) return false;
        if (monster.Binding is { } current && !ReferenceEquals(current, capture.Binding)) return false;
        if (capture.Area.Monsters.GetValueOrDefault(capture.MonsterId) == monster) return true;
        if (!allowRemoved) return false;
        // Removed/dead monster (including the window while MonsterTable.Remove clears the binding): accept unless
        // another monster has taken its id in the captured area.
        return !capture.Area.Monsters.TryGetValue(capture.MonsterId, out var occupant) || ReferenceEquals(occupant, monster);
    }

    internal static void ProcessMonsterPartHitLocked(Player player, SpawnedMonster monster, MonsterPartState parts,
        int damage, (int X, int Y) monsterPos, (int X, int Y) attackerPos, double now)
    {
        var area = player.Area;
        var instance = player.Instance;
        uint id = monster.ObjectId;
        if (monster.Parts != parts || monster.Binding is not { } binding || binding.Area != area || binding.Id != id) return;
        if (area.Monsters.GetValueOrDefault(id) != monster) return;
        long generation;
        lock (parts) generation = parts.Generation;
        ProcessMonsterPartHitLocked(player, monster,
            new MonsterPartHitCapture(parts, generation, binding, area, instance, id), damage, monsterPos, attackerPos, now);
    }

    internal static void ProcessMonsterPartHitLocked(Player player, SpawnedMonster monster, MonsterPartHitCapture capture,
        int damage, (int X, int Y) monsterPos, (int X, int Y) attackerPos, double now)
    {
        var area = capture.Area;
        var instance = capture.Instance;
        var parts = capture.Parts;
        uint id = capture.MonsterId;
        float facing;
        IReadOnlyList<MonsterPartHitResult> hits;
        lock (parts)
        {
            if (parts.Generation != capture.Generation || !PartCaptureCurrent(monster, capture, allowRemoved: true)) return;
            facing = PartFacing(monster, now);
            hits = parts.ApplyDirectionalDamage(damage, monsterPos, attackerPos, facing);
            if (hits.Count == 0) return;
            bool broke = false;
            foreach (var hit in hits)
            {
                if (!hit.JustBroke) continue;
                broke = true;
                TrackPartMonster(monster);
                ApplyPartBreakStats(monster, hit, area, instance);
            }
            if (!broke && !MonsterKitHooks.HasPartDamagedObservers && !MonsterKitHooks.HasPartStaggeredObservers
                && !MonsterKitHooks.HasPartBrokenObservers) return;
        }

        var gate = LevelUpdatesFor(player).Gate;
        _ = AreaFrames.Start(async () =>
        {
            // Outside a frame Start uses the thread pool and can race the enclosing hit.
            lock (gate) { }
            if (CurrentGameRules)
                await DispatchPartHits(player, capture, monster, facing, hits, monsterPos, now);
        });
    }

    static float PartFacing(SpawnedMonster monster, double now)
    {
        float facing = monster.FacingRadians ?? (monster.Walk.KnownFacing(now) is { } dir
            ? MathF.Atan2(dir.X, -dir.Y) : monster.SpawnFacingRadians);
        return float.IsFinite(facing) ? facing : 0f;
    }

    static async Task DispatchPartHits(Player preferred, MonsterPartHitCapture capture, SpawnedMonster monster,
        float facing, IReadOnlyList<MonsterPartHitResult> hits, (int X, int Y) at, double now)
    {
        var area = capture.Area;
        var instance = capture.Instance;
        uint id = capture.MonsterId;
        var parts = capture.Parts;
        bool Current() => !retiringPartProps && parts.Generation == capture.Generation
            && PartCaptureCurrent(monster, capture, allowRemoved: true);
        foreach (var hit in hits)
        {
            if (!Current()) return;
            Player? Resolve() => Current() ? ResolveLiveAreaViewer(preferred, area, instance) : null;
            if (MonsterKitHooks.HasPartDamagedObservers)
                MonsterKitHooks.NotifyPartDamaged(Resolve, id, monster, hit, now);
            if (hit.Staggered && MonsterKitHooks.HasPartStaggeredObservers)
                MonsterKitHooks.NotifyPartStaggered(Resolve, id, monster, hit, now);
            if (hit.JustBroke && MonsterKitHooks.HasPartBrokenObservers)
                MonsterKitHooks.NotifyPartBroken(Resolve, id, monster, hit, now);
        }
        foreach (var hit in hits)
        {
            if (!Current()) return;
            if (hit.JustBroke)
                await ApplyPartBreakVisualsAsync(preferred, capture, monster, hit, at, facing, Current);
        }
    }

    // Eviction and removal can run under a different private view than the original create.
    static async Task RemovePartVisual(Player player, GameArea area, InstanceState? instance, uint id, SeveredProp prop)
    {
        Player? owner = prop.Owner is not null && prop.Owner.TryGetTarget(out var target) ? target : null;
        var saved = Program.ViewOf.Value;
        if (prop.Owner is not null) Program.ViewOf.Value = owner;
        HashSet<Player>? removed = null;
        try
        {
            if (owner is not null || prop.Owner is null)
            {
                if (await SendMonsterUpdate(player, area, instance, id, async viewer =>
                {
                    bool ok = await TrySendWorldRemoval(viewer, id, still: () => IsLiveAreaViewer(viewer, area, instance));
                    if (ok) (removed ??= new(ReferenceEqualityComparer.Instance)).Add(viewer);
                    return ok;
                })) return;
            }
        }
        catch (Exception ex) { TracePartFailure(ex); }
        finally { Program.ViewOf.Value = saved; }
        var direct = prop.Direct;
        if (prop.Direct is not null && removed is not null)
            direct = [.. prop.Direct.Where(weak => !weak.TryGetTarget(out var viewer) || !removed.Contains(viewer))];
        RetirePartObject(area, id, direct, prop.Owner);
    }

    static void RetirePartObject(GameArea area, uint id, List<WeakReference<Player>>? direct = null, WeakReference<Player>? owner = null)
    {
        void Remove(GameArea world)
        {
            // Direct recipients without a running frame never drain the area delta.
            if (direct is not null)
                foreach (var weak in direct)
                    if (weak.TryGetTarget(out var viewer)) _ = RemoveDirect(viewer);
            try
            {
                if (owner is null) world.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
                else if (owner.TryGetTarget(out var recipient) && ReferenceEquals(recipient.Area, world) && !recipient.Closed)
                    world.Delta.Add(id, InstanceProtocol.RemoveObject(id), kind: AreaDelta.Kind.Remove, only: recipient);
            }
            catch (Exception ex) { TracePartFailure(ex); }
        }
        async Task RemoveDirect(Player viewer)
        {
            bool Current() => !viewer.Closed && !viewer.LeavingArea && ReferenceEquals(viewer.Area, area)
                && !viewer.Connection.WorldOutput.Started && !viewer.Connection.LockstepClient;
            try { if (Current()) await TrySendWorldRemoval(viewer, id, still: Current); }
            catch (Exception ex) { TracePartFailure(ex); }
        }
        if (area.Driven && !area.Owned) area.Defer(Remove);
        else Remove(area);
    }

    static void TracePartFailure(Exception ex)
    {
        if (ServerTrace.Combat) Console.WriteLine($"[gateway] monster part visual failed: {ex.Message}");
    }

    static void ApplyPartBreakStats(SpawnedMonster monster, MonsterPartHitResult hit, GameArea? area = null,
        InstanceState? instance = null)
    {
        if (!hit.JustBroke || hit.Part.Definition.BreakStats is not { Count: > 0 } breakStats) return;
        var sums = new Dictionary<uint, long>(breakStats.Count);
        for (int i = 0; i < breakStats.Count; i++)
        {
            var (statKey, value) = breakStats[i];
            sums[statKey] = sums.GetValueOrDefault(statKey) + value;
        }
        var dict = new Dictionary<uint, int>(sums.Count);
        foreach (var (statKey, total) in sums)
            dict[statKey] = (int)Math.Clamp(total, int.MinValue, int.MaxValue);
        string key = MonsterPartDefinition.BreakStatKey(hit.Part.Slot);
        long version = monster.SetTemporaryStatsVersioned(key, dict);
        var state = StateOf(hit.Part);
        state.Area ??= area;
        state.Instance ??= instance;
        state.StatKey = key;
        state.StatVersion = version;
        TrackPartMonster(monster);
    }

    static async Task ApplyPartBreakVisualsAsync(Player preferred, MonsterPartHitCapture capture, SpawnedMonster monster,
        MonsterPartHitResult hit, (int X, int Y) monsterPos, float rotation, Func<bool> current)
    {
        var area = capture.Area;
        var instance = capture.Instance;
        var parts = capture.Parts;
        var generation = capture.Generation;
        uint monsterId = capture.MonsterId;

        uint? attachedId = null;
        lock (parts)
        {
            if (current() && parts.Generation == generation)
                attachedId = hit.Part.TakeAttachedVisual(area);
        }
        if (attachedId is uint attached)
        {
            // Bound visuals are shared replay effects, including ones created outside the prop table.
            TryDetachPartProp(area, attached, out var attachedProp);
            await RemovePartVisual(preferred, area, instance, attached, attachedProp);
        }
        if (current() && hit.Part.Definition.StateMachineFlag is { Length: > 0 } flag)
        {
            try
            {
                bool present = area.Monsters.GetValueOrDefault(monsterId) == monster;
                Player? stateViewer = present ? ResolveLiveAreaViewer(preferred, area, instance) : null;
                byte[]? packet = null;
                bool stateSet = false;
                lock (parts)
                {
                    if (current() && parts.Generation == generation && monster.States?.TryGet(flag, out int previous) == true
                        && TrySetPartState(monster, area, instance, stateViewer, monsterId, flag,
                            hit.Part.Definition.StateMachineBrokenValue, out packet))
                    {
                        stateSet = true;
                        var state = StateOf(hit.Part);
                        state.Area = area;
                        state.Instance = instance;
                        state.StateFlag = flag;
                        state.StatePreviousValue = previous;
                        state.StateBrokenValue = hit.Part.Definition.StateMachineBrokenValue;
                        state.StateSequence = Interlocked.Increment(ref partStateSequence);
                        TrackPartMonster(monster);
                    }
                }
                if (stateSet && present && stateViewer is not null && packet is not null)
                    await SendMonsterUpdate(stateViewer, area, instance, monsterId, viewer =>
                        SendWorldRecord(viewer, monsterId, () => current() && area.Monsters.GetValueOrDefault(monsterId) == monster
                            && monster.States is { } states
                            ? InstanceEntities.StateMachineUpdate(monsterId, (byte)MonsterStateMachine.ComponentIndex(monster.Variety), states)
                            : null, null, still: () => current() && area.Monsters.GetValueOrDefault(monsterId) == monster
                                && IsLiveAreaViewer(viewer, area, instance)));
            }
            catch (Exception ex) { TracePartFailure(ex); }
        }
        if (current() && hit.Part.Definition.SeveredPropAoPath is { Length: > 0 } aoPath)
        {
            var saved = Program.ViewOf.Value;
            try
            {
                if (IsSharedMonsterEntity(area, instance, monsterId)) Program.ViewOf.Value = null;
                uint propId = await SpawnPartProp(preferred, area, instance, monsterPos, aoPath,
                    hit.Part.Definition.SeveredPropScale, rotation, null, null, current, hit.Part, requireLiveViewer: false);
                if (propId == 0) return;
                bool registered = false;
                lock (parts)
                {
                    if (current() && parts.Generation == generation)
                    {
                        lock (hit.Part)
                        {
                            PartPropAreas.AddOrUpdate(hit.Part, area);
                            hit.Part.SeveredPropObjectId = propId;
                        }
                        var state = StateOf(hit.Part);
                        state.Area = area;
                        state.Instance = instance;
                        TrackPartMonster(monster);
                        registered = true;
                    }
                }
                if (!registered) RetirePartProp(area, propId);
            }
            catch (Exception ex) { TracePartFailure(ex); }
            finally { Program.ViewOf.Value = saved; }
        }
    }
}

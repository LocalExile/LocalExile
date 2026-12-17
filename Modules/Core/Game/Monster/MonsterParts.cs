using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int MaxSeveredPropsPerArea = 256;

    readonly record struct SeveredProp(AreaTimer? Timer, List<WeakReference<Player>>? Direct, WeakReference<Player>? Owner);

    sealed class AreaSeveredProps
    {
        public readonly Lock Gate = new();
        public readonly OrderedDictionary<uint, SeveredProp> Props = [];
    }

    static volatile bool retiringPartProps;
    static readonly RuleTable<GameArea, AreaSeveredProps> SeveredPartProps = new();

    /// <summary>Attaches a multi-part hitbox/break state to <paramref name="monster"/>.</summary>
    public static MonsterPartState AttachMonsterParts(SpawnedMonster monster, IEnumerable<MonsterPartDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(monster);
        var state = new MonsterPartState(definitions);
        ResetMonsterParts(monster);
        monster.Parts = state;
        return state;
    }

    static readonly RuleTable<MonsterPartRuntime, GameArea> PartPropAreas = new();

    /// <summary>On the owning frame, reset counters and retire the break modifiers and props.</summary>
    public static void ResetMonsterParts(SpawnedMonster monster)
    {
        monster.ActiveArea?.AssertOwner();
        if (monster.Parts is not { } parts) return;
        List<(GameArea Area, uint Id)>? retire = null;
        lock (parts)
        {
            parts.Reset();
            foreach (var part in parts.All)
            {
                if (part.Definition.BreakStats is { Count: > 0 })
                    monster.RemoveTemporaryStats($"part_break:{part.Slot}");
                if (part.SeveredPropObjectId is uint id && PartPropAreas.TryGetValue(part, out var area))
                {
                    (retire ??= []).Add((area, id));
                    PartPropAreas.Remove(part);
                }
                part.SeveredPropObjectId = null;
            }
        }
        if (retire is not null)
            foreach (var (area, id) in retire) RetirePartProp(area, id);
    }

    static bool TryDetachPartProp(GameArea area, uint id, out SeveredProp prop)
    {
        prop = default;
        if (!SeveredPartProps.TryGetValue(area, out var table)) return false;
        lock (table.Gate)
            if (!table.Props.Remove(id, out prop)) return false;
        prop.Timer?.Cancel();
        return true;
    }

    static void RetirePartProp(GameArea area, uint id)
    {
        if (TryDetachPartProp(area, id, out var prop))
            RetirePartObject(area, id, prop.Direct, prop.Owner);
    }

    /// <summary>
    /// Applies explicit hit-attributed damage to a named part on <paramref name="monster"/>, firing part hooks,
    /// applying <see cref="MonsterPartDefinition.BreakStats"/>, updating any <c>StateMachine</c> flag, removing any
    /// attached intact visual, and spawning a severed-part world prop if configured.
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
            double now = AreaTime(player);
            float facing;
            using (ProjectileMutation(player, advance: false))
            lock (parts)
            {
                if (monster.Binding != binding || !MonsterFlight.IsCurrent(player, monsterId, monster) || monster.Parts != parts
                    || parts.Generation != generation || !parts.TryApplyDamage(partId, damage, out hit)) return null;
                facing = PartFacing(monster, now);
                ApplyPartBreakStats(monster, hit);
            }
            await DispatchPartHits(player, area, instance, monsterId, monster, binding, parts, generation, facing, [hit], monster.Walk.Position(now), now);
            return hit;
        }
    }

    /// <summary>
    /// Spawns a severed-part world prop (<see cref="EffectObject"/>) at <paramref name="at"/> and tracks it for
    /// bounded area cleanup and module-unload teardown. Returns the allocated object id, or <c>0</c> if creation
    /// could not be broadcast.
    /// </summary>
    public static Task<uint> SpawnSeveredPartPropAsync(Player player, (int X, int Y) at, string aoPath,
        float scale = 1f, float rotation = 0f, double? lifetimeSeconds = null, string? log = null) =>
        SpawnPartProp(player, at, aoPath, scale, rotation, lifetimeSeconds, log, null);

    static async Task<uint> SpawnPartProp(Player player, (int X, int Y) at, string aoPath,
        float scale, float rotation, double? lifetimeSeconds, string? log, Func<bool>? current)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (string.IsNullOrWhiteSpace(aoPath))
            throw new ArgumentException("Severed prop .ao path must be non-empty.", nameof(aoPath));
        if (aoPath.Length > MonsterPartDefinition.MaxPropPathLength)
            throw new ArgumentOutOfRangeException(nameof(aoPath), "Prop path exceeds the create packet limit.");
        if (!float.IsFinite(scale) || scale <= 0f || scale > 100f)
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Scale must be finite and in (0, 100].");
        if (!float.IsFinite(rotation))
            throw new ArgumentOutOfRangeException(nameof(rotation), rotation, "Rotation must be finite.");
        if (lifetimeSeconds is double life && (!double.IsFinite(life) || life <= 0d || life > 86_400d))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), lifetimeSeconds, "Lifetime must be finite and in (0, 86400].");

        var area = player.Area;
        var instance = player.Instance;
        if (retiringPartProps || player.Closed || player.LeavingArea) return 0;

        uint id = player.TakeObjectId();
        var obj = new EffectObject(at.X, at.Y, aoPath)
        {
            Scale = scale,
            Rotation = rotation,
            Flags0 = EffectObject.FixedRotation,
        };
        byte[] blob = obj.Blob();
        var table = SeveredPartProps.GetOrCreateValue(area);
        List<WeakReference<Player>>? direct = null;
        WeakReference<Player>? owner = Program.ViewOf.Value is { } scope ? new(scope) : null;
        bool created;
        try
        {
            created = await SendMonsterUpdate(player, area, instance, id, async viewer =>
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
                    return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob);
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

        uint retire = 0;
        SeveredProp cancelled = new(null, direct, owner);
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
                    ? SchedulePartExpiry(area, id, seconds) : null, direct, owner));
            }
        }
        cancelled.Timer?.Cancel();
        if (retire != 0) await RemovePartVisual(player, area, instance, retire, cancelled);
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
        if (propObjectId == 0 || !TryDetachPartProp(area, propObjectId, out var prop)) return false;
        await RemovePartVisual(player, area, instance, propObjectId, prop);
        return true;
    }

    internal static void RemoveSeveredPartPropsOnUnload()
    {
        retiringPartProps = true;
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
                RetirePartObject(area, id, prop.Direct, prop.Owner);
            }
        }
    }

    internal static void ProcessMonsterPartHitLocked(Player player, SpawnedMonster monster, MonsterPartState parts,
        int damage, (int X, int Y) monsterPos, (int X, int Y) attackerPos, double now)
    {
        var area = player.Area;
        var instance = player.Instance;
        uint id = monster.ObjectId;
        if (monster.Binding is not { } binding || binding.Area != area || binding.Id != id) return;
        if (monster.Parts != parts || area.Monsters.GetValueOrDefault(id) != monster) return;
        var generation = parts.Generation;
        var facing = PartFacing(monster, now);
        var hits = parts.ApplyDirectionalDamage(damage, monsterPos, attackerPos, facing);
        if (hits.Count == 0) return;
        foreach (var hit in hits) ApplyPartBreakStats(monster, hit);

        var gate = LevelUpdatesFor(player).Gate;
        _ = AreaFrames.Start(async () =>
        {
            // Outside a frame Start uses the thread pool and can race the enclosing hit.
            lock (gate) { }
            if (CurrentGameRules)
                await DispatchPartHits(player, area, instance, id, monster, binding, parts, generation, facing, hits, monsterPos, now);
        });
    }

    static float PartFacing(SpawnedMonster monster, double now)
    {
        float facing = monster.FacingRadians ?? (monster.Walk.KnownFacing(now) is { } dir
            ? MathF.Atan2(dir.Y, dir.X) : monster.SpawnFacingRadians);
        return float.IsFinite(facing) ? facing : 0f;
    }

    static async Task DispatchPartHits(Player player, GameArea area, InstanceState? instance, uint id, SpawnedMonster monster,
        SpawnedMonster.AreaBinding binding, MonsterPartState parts, long generation, float facing, IReadOnlyList<MonsterPartHitResult> hits, (int X, int Y) at, double now)
    {
        bool Current() => !retiringPartProps && monster.Binding == binding && monster.ObjectId == id && monster.Parts == parts && generation == parts.Generation
            && area.Monsters.GetValueOrDefault(id) == monster;
        foreach (var hit in hits)
        {
            if (!Current()) return;
            Player? Resolve() => Current() ? ResolveLiveAreaViewer(player, area, instance) : null;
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
                await ApplyPartBreakVisualsAsync(player, area, instance, id, monster, hit, at, facing, Current);
        }
    }

    // Eviction and removal can run under a different private view than the original create.
    static async Task RemovePartVisual(Player player, GameArea area, InstanceState? instance, uint id, SeveredProp prop)
    {
        Player? owner = null;
        if (prop.Owner is not null && !prop.Owner.TryGetTarget(out owner)) return;
        var saved = Program.ViewOf.Value;
        Program.ViewOf.Value = owner;
        try
        {
            if (await SendMonsterUpdate(player, area, instance, id, viewer =>
                TrySendWorldRemoval(viewer, id, still: () => IsLiveAreaViewer(viewer, area, instance)))) return;
        }
        catch (Exception ex) { TracePartFailure(ex); }
        finally { Program.ViewOf.Value = saved; }
        RetirePartObject(area, id, owner: prop.Owner);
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

    static void ApplyPartBreakStats(SpawnedMonster monster, MonsterPartHitResult hit)
    {
        if (!hit.JustBroke || hit.Part.Definition.BreakStats is not { Count: > 0 } breakStats)
            return;
        var dict = new Dictionary<uint, int>(breakStats.Count);
        for (int i = 0; i < breakStats.Count; i++)
        {
            var (statKey, value) = breakStats[i];
            dict[statKey] = (int)Math.Clamp((long)dict.GetValueOrDefault(statKey) + value, int.MinValue, int.MaxValue);
        }
        monster.SetTemporaryStats($"part_break:{hit.Part.Slot}", dict);
    }

    static async Task ApplyPartBreakVisualsAsync(Player preferred, GameArea area, InstanceState? instance,
        uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, (int X, int Y) monsterPos, float rotation, Func<bool> current)
    {
        if (hit.Part.TakeAttachedVisual(area) is uint attachedId)
        {
            // Bound visuals are shared replay effects, including ones created outside the prop table.
            TryDetachPartProp(area, attachedId, out var prop);
            await RemovePartVisual(preferred, area, instance, attachedId, prop);
        }
        if (current() && hit.Part.Definition.StateMachineFlag is { Length: > 0 } flag)
        {
            try
            {
                var stateViewer = ResolveLiveAreaViewer(preferred, area, instance);
                if (MonsterStateMachine.TrySet(instance, stateViewer, monsterId, monster, flag, hit.Part.Definition.StateMachineBrokenValue, out var packet)
                    && stateViewer is not null && packet is not null)
                    await SendMonsterUpdate(stateViewer, area, instance, monsterId, viewer =>
                        SendWorldRecord(viewer, monsterId, () => current() && monster.States is { } states
                            ? InstanceEntities.StateMachineUpdate(monsterId, (byte)MonsterStateMachine.ComponentIndex(monster.Variety), states)
                            : null, null, still: () => current() && IsLiveAreaViewer(viewer, area, instance)));
            }
            catch (Exception ex) { TracePartFailure(ex); }
        }
        if (current() && hit.Part.Definition.SeveredPropAoPath is { Length: > 0 } aoPath
            && ResolveLiveAreaViewer(preferred, area, instance) is { } propViewer)
        {
            var saved = Program.ViewOf.Value;
            try
            {
                if (instance?.World.MonsterOrigins.ContainsKey(monsterId) == true) Program.ViewOf.Value = null;
                uint propId = await SpawnPartProp(propViewer, monsterPos, aoPath,
                    hit.Part.Definition.SeveredPropScale, rotation, null, null, current);
                if (propId == 0) return;
                if (!current()) RetirePartProp(area, propId);
                else
                {
                    PartPropAreas.AddOrUpdate(hit.Part, area);
                    hit.Part.SeveredPropObjectId = propId;
                }
            }
            catch (Exception ex) { TracePartFailure(ex); }
            finally { Program.ViewOf.Value = saved; }
        }
    }
}

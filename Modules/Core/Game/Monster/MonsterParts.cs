using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int MaxSeveredPropsPerArea = 256;

    sealed class AreaSeveredProps
    {
        public readonly Lock Gate = new();
        public readonly OrderedDictionary<uint, AreaTimer?> Props = [];
    }

    static volatile bool retiringPartProps;
    static readonly RuleTable<GameArea, AreaSeveredProps> SeveredPartProps = new();

    /// <summary>Attaches a multi-part hitbox/break state to <paramref name="monster"/>.</summary>
    public static MonsterPartState AttachMonsterParts(SpawnedMonster monster, IEnumerable<MonsterPartDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(monster);
        var state = new MonsterPartState(definitions);
        monster.Parts = state;
        return state;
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
        if (retiringPartProps || monster.Dead || monster.Life == 0 || monster.Parts is not { } parts || damage <= 0) return null;
        if (!parts.TryApplyDamage(partId, damage, out var hit)) return null;

        var area = player.Area;
        var instance = player.Instance;
        double now = AreaTime(player);
        ApplyPartBreakStats(monster, hit);
        NotifyPartHooks(player, monsterId, monster, hit, now);

        if (hit.JustBroke)
            await ApplyPartBreakVisualsAsync(player, area, instance, monsterId, monster, hit, monster.Walk.Position(now));

        return hit;
    }

    /// <summary>
    /// Spawns a severed-part world prop (<see cref="EffectObject"/>) at <paramref name="at"/> and tracks it for
    /// bounded area cleanup and module-unload teardown. Returns the allocated object id, or <c>0</c> if creation
    /// could not be broadcast.
    /// </summary>
    public static async Task<uint> SpawnSeveredPartPropAsync(Player player, (int X, int Y) at, string aoPath,
        float scale = 1f, float rotation = 0f, double? lifetimeSeconds = null, string? log = null)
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
        bool created;
        try
        {
            created = await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
                log ?? $"0x02bb severed part prop 0x{id:x} ({aoPath})",
                still: () => !retiringPartProps && IsLiveAreaViewer(player, area, instance),
                wake: true, awaitBirth: false);
        }
        catch
        {
            // A write can fail after its replay record has already been published.
            RetireSharedPartObject(area, id);
            throw;
        }
        if (!created) return 0;

        uint retire = 0;
        AreaTimer? cancelled = null;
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
                table.Props.Add(id, lifetimeSeconds is double seconds
                    ? SchedulePartExpiry(area, table, id, seconds) : null);
            }
        }
        cancelled?.Cancel();
        if (retire != 0) await RemoveAreaObjectAsync(player, area, instance, retire, null);
        return retire == id ? 0 : id;
    }

    // Area time pauses with the simulation. No player or connection survives in the timer.
    static AreaTimer SchedulePartExpiry(GameArea area, AreaSeveredProps table, uint id, double seconds) =>
        area.Timers.After(area.Frame, AreaDelayFrames(seconds), _ =>
        {
            lock (table.Gate)
            {
                if (!table.Props.Remove(id)) return;
            }
            RetireSharedPartObject(area, id);
        }, source: CombatLifetime);

    /// <summary>Removes a previously spawned severed-part world prop from the area.</summary>
    public static async Task<bool> RemoveSeveredPartPropAsync(Player player, uint propObjectId)
    {
        ArgumentNullException.ThrowIfNull(player);
        var area = player.Area;
        var instance = player.Instance;
        if (propObjectId == 0 || !SeveredPartProps.TryGetValue(area, out var table)) return false;
        AreaTimer? timer;
        lock (table.Gate)
        {
            if (!table.Props.Remove(propObjectId, out timer)) return false;
        }
        timer?.Cancel();
        await RemoveAreaObjectAsync(player, area, instance, propObjectId, null);
        return true;
    }

    internal static void RemoveSeveredPartPropsOnUnload()
    {
        retiringPartProps = true;
        foreach (var (area, table) in SeveredPartProps)
        {
            KeyValuePair<uint, AreaTimer?>[] entries;
            lock (table.Gate)
            {
                entries = [.. table.Props];
                table.Props.Clear();
            }
            foreach (var (id, timer) in entries)
            {
                timer?.Cancel();
                RetireSharedPartObject(area, id);
            }
        }
    }

    internal static void ProcessMonsterPartHitLocked(Player player, SpawnedMonster monster, MonsterPartState parts,
        int damage, (int X, int Y) monsterPos, (int X, int Y) attackerPos, double now)
    {
        var hits = parts.ApplyDirectionalDamage(damage, monsterPos, attackerPos, monster.FacingRadians);
        if (hits.Count == 0) return;

        var area = player.Area;
        var instance = player.Instance;
        uint monsterId = monster.ObjectId;
        List<MonsterPartHitResult>? brokenVisuals = null;
        for (int i = 0; i < hits.Count; i++)
        {
            var hit = hits[i];
            if (hit.JustBroke)
            {
                ApplyPartBreakStats(monster, hit);
                if (hit.Part.AttachedVisualObjectId is > 0
                    || !string.IsNullOrWhiteSpace(hit.Part.Definition.StateMachineFlag)
                    || !string.IsNullOrWhiteSpace(hit.Part.Definition.SeveredPropAoPath))
                {
                    (brokenVisuals ??= []).Add(hit);
                }
            }
            NotifyPartHooks(player, monsterId, monster, hit, now);
        }

        if (brokenVisuals is not null)
        {
            _ = AreaFrames.Start(async () =>
            {
                for (int i = 0; i < brokenVisuals.Count; i++)
                {
                    if (retiringPartProps || !CurrentGameRules) return;
                    try
                    {
                        await ApplyPartBreakVisualsAsync(player, area, instance, monsterId, monster, brokenVisuals[i], monsterPos);
                    }
                    catch (Exception ex) { TracePartFailure(ex); }
                }
            });
        }
    }

    static async Task RemoveAreaObjectAsync(Player preferred, GameArea area, InstanceState? instance, uint objectId, string? log)
    {
        if (ResolveLiveAreaViewer(preferred, area, instance) is { } viewer)
        {
            try
            {
                if (await TrySendWorldRemoval(viewer, objectId, log, still: () => IsLiveAreaViewer(viewer, area, instance)))
                    return;
            }
            catch (Exception ex) { TracePartFailure(ex); }
        }
        RetireSharedPartObject(area, objectId);
    }

    static void RetireSharedPartObject(GameArea area, uint id)
    {
        void Remove(GameArea world)
        {
            try { world.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id)); }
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
        monster.SetTemporaryStats($"part_break:{hit.PartId}", dict);
        monster.RebuildStats();
    }

    static void NotifyPartHooks(Player player, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now)
    {
        if (MonsterKitHooks.HasPartDamagedObservers)
            MonsterKitHooks.NotifyPartDamaged(player, monsterId, monster, hit, now);
        if (hit.Staggered && MonsterKitHooks.HasPartStaggeredObservers)
            MonsterKitHooks.NotifyPartStaggered(player, monsterId, monster, hit, now);
        if (hit.JustBroke && MonsterKitHooks.HasPartBrokenObservers)
            MonsterKitHooks.NotifyPartBroken(player, monsterId, monster, hit, now);
    }

    static async Task ApplyPartBreakVisualsAsync(Player preferred, GameArea area, InstanceState? instance,
        uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, (int X, int Y) monsterPos)
    {
        if (hit.Part.AttachedVisualObjectId is uint attachedId && attachedId != 0)
        {
            await RemoveAreaObjectAsync(preferred, area, instance, attachedId,
                $"0x02bd part visual 0x{attachedId:x} removed ({hit.PartId})");
            if (hit.Part.AttachedVisualObjectId == attachedId) hit.Part.AttachedVisualObjectId = null;
        }
        if (!retiringPartProps && ReferenceEquals(area.Monsters.GetValueOrDefault(monsterId), monster)
            && hit.Part.Definition.StateMachineFlag is { Length: > 0 } flag
            && ResolveLiveAreaViewer(preferred, area, instance) is { } stateViewer)
        {
            try
            {
                await SetMonsterStateAsync(stateViewer, monsterId, monster, flag, hit.Part.Definition.StateMachineBrokenValue);
            }
            catch (Exception ex) { TracePartFailure(ex); }
        }
        if (!retiringPartProps && hit.Part.Definition.SeveredPropAoPath is { Length: > 0 } aoPath
            && ResolveLiveAreaViewer(preferred, area, instance) is { } propViewer)
        {
            try
            {
                float rotation = monster.FacingRadians;
                if (!float.IsFinite(rotation)) rotation = 0f;
                uint propId = await SpawnSeveredPartPropAsync(propViewer, monsterPos, aoPath,
                    scale: hit.Part.Definition.SeveredPropScale, rotation: rotation);
                if (propId != 0) hit.Part.SeveredPropObjectId = propId;
            }
            catch (Exception ex) { TracePartFailure(ex); }
        }
    }
}

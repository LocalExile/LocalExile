using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int MaxSeveredPropsPerArea = 256;

    sealed class AreaSeveredProps
    {
        public readonly Lock Gate = new();
        public readonly Dictionary<uint, double> Props = [];
        public readonly Queue<uint> Order = [];
    }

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
        if (monster.Parts is not { } parts || damage <= 0) return null;
        if (!parts.TryApplyDamage(partId, damage, out var hit)) return null;

        double now = AreaTime(player);
        ApplyPartBreakStats(monster, hit);
        NotifyPartHooks(player, monsterId, monster, hit, now);

        if (hit.JustBroke)
            await ApplyPartBreakVisualsAsync(player, monsterId, monster, hit, monster.Walk.Position(now));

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
        if (!float.IsFinite(scale) || scale <= 0f || scale > 100f)
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Scale must be finite and in (0, 100].");
        if (!float.IsFinite(rotation))
            throw new ArgumentOutOfRangeException(nameof(rotation), rotation, "Rotation must be finite.");
        if (lifetimeSeconds is double life && (!double.IsFinite(life) || life <= 0d || life > 86_400d))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), lifetimeSeconds, "Lifetime must be finite and in (0, 86400].");

        var area = player.Area;
        if (player.Closed || player.LeavingArea) return 0;

        uint id = player.TakeObjectId();
        var obj = new EffectObject(at.X, at.Y, aoPath)
        {
            Scale = scale,
            Rotation = rotation,
            Flags0 = EffectObject.FixedRotation,
        };
        byte[] blob = obj.Blob();
        double expiresAt = lifetimeSeconds is double s ? AreaTime(player) + s : double.PositiveInfinity;

        bool created = await SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
            log ?? $"0x02bb severed part prop 0x{id:x} ({aoPath})",
            still: () => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area),
            wake: true, awaitBirth: false);
        if (!created) return 0;

        List<uint>? evicted = null;
        var table = SeveredPartProps.GetOrCreateValue(area);
        lock (table.Gate)
        {
            table.Props[id] = expiresAt;
            table.Order.Enqueue(id);
            while (table.Props.Count > MaxSeveredPropsPerArea && table.Order.Count > 0)
            {
                uint oldest = table.Order.Dequeue();
                if (table.Props.Remove(oldest))
                    (evicted ??= []).Add(oldest);
            }
        }
        if (evicted is not null)
        {
            for (int i = 0; i < evicted.Count; i++)
            {
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)) break;
                await SendWorldRemoval(player, evicted[i], null);
            }
        }

        if (lifetimeSeconds is double delay)
        {
            _ = AreaFrames.Start(async () =>
            {
                try
                {
                    await AreaDelay(player, delay);
                    if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area))
                        return;
                    bool shouldRemove;
                    lock (table.Gate) shouldRemove = table.Props.Remove(id);
                    if (shouldRemove)
                        await SendWorldRemoval(player, id, null);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
        }
        return id;
    }

    /// <summary>Removes a previously spawned severed-part world prop from the area.</summary>
    public static async Task<bool> RemoveSeveredPartPropAsync(Player player, uint propObjectId)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (propObjectId == 0) return false;
        var area = player.Area;
        bool tracked = false;
        if (SeveredPartProps.TryGetValue(area, out var table))
        {
            lock (table.Gate) tracked = table.Props.Remove(propObjectId);
        }
        if (!tracked) return false;
        if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area))
            await SendWorldRemoval(player, propObjectId, null);
        return true;
    }

    /// <summary>Removes all tracked severed-part world props on Game module unload.</summary>
    internal static void RemoveSeveredPartPropsOnUnload()
    {
        foreach (var (area, table) in SeveredPartProps)
        {
            void Remove(GameArea world)
            {
                uint[] ids;
                lock (table.Gate)
                {
                    ids = [.. table.Props.Keys];
                    table.Props.Clear();
                    table.Order.Clear();
                }
                for (int i = 0; i < ids.Length; i++)
                    world.Delta.RemoveSharedObject(ids[i], InstanceProtocol.RemoveObject(ids[i]));
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }

    internal static void ProcessMonsterPartHitLocked(Player player, SpawnedMonster monster, MonsterPartState parts,
        int damage, (int X, int Y) monsterPos, (int X, int Y) attackerPos, double now)
    {
        var hits = parts.ApplyDirectionalDamage(damage, monsterPos, attackerPos, monster.FacingRadians);
        if (hits.Count == 0) return;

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
            var area = player.Area;
            var pos = monsterPos;
            _ = AreaFrames.Start(async () =>
            {
                try
                {
                    for (int i = 0; i < brokenVisuals.Count; i++)
                    {
                        if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area))
                            return;
                        await ApplyPartBreakVisualsAsync(player, monsterId, monster, brokenVisuals[i], pos);
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
        }
    }

    static void ApplyPartBreakStats(SpawnedMonster monster, MonsterPartHitResult hit)
    {
        if (!hit.JustBroke || hit.Part.Definition.BreakStats is not { Count: > 0 } breakStats)
            return;
        var dict = new Dictionary<uint, int>(breakStats.Count);
        for (int i = 0; i < breakStats.Count; i++)
        {
            var (statKey, value) = breakStats[i];
            dict[statKey] = dict.GetValueOrDefault(statKey) + value;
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

    static async Task ApplyPartBreakVisualsAsync(Player player, uint monsterId, SpawnedMonster monster,
        MonsterPartHitResult hit, (int X, int Y) monsterPos)
    {
        var area = player.Area;
        if (hit.Part.AttachedVisualObjectId is uint attachedId && attachedId != 0)
        {
            hit.Part.AttachedVisualObjectId = null;
            if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area))
                await SendWorldRemoval(player, attachedId, $"0x02bd part visual 0x{attachedId:x} removed ({hit.PartId})");
        }
        if (hit.Part.Definition.StateMachineFlag is { Length: > 0 } flag
            && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area))
        {
            await SetMonsterStateAsync(player, monsterId, monster, flag, hit.Part.Definition.StateMachineBrokenValue);
        }
        if (hit.Part.Definition.SeveredPropAoPath is { Length: > 0 } aoPath
            && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area))
        {
            uint propId = await SpawnSeveredPartPropAsync(player, monsterPos, aoPath,
                scale: hit.Part.Definition.SeveredPropScale, rotation: monster.FacingRadians);
            if (propId != 0) hit.Part.SeveredPropObjectId = propId;
        }
    }
}

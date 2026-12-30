using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Shrines;

/// <summary>
/// Permanent and conditional gear/passive shrine buffs (<c>Blunderbore</c>, <c>Soulcord</c>), scaled by
/// <c>shrine_buff_effect_on_self_+% </c> and reflected on both character stats and the client buff bar.
/// </summary>
public static class ShrineGearEffects
{
    static readonly (uint Stat, string ShrineId, bool FlaskGated)[] Sources =
    [
        (global::Stat.HasUniqueMassiveShrineEffect, "MassiveLesser", false),
        (global::Stat.HasUniqueBrutalShrineEffect, "BrutalLesser", false),
        (global::Stat.SoulcordHaveMassiveShrineEffectIfAffectedByNoFlasks, "Massive", true),
        (global::Stat.SoulcordHaveDiamondShrineEffectIfAffectedByNoFlasks, "Criticals", true),
        (global::Stat.SoulcordHaveResonatingShrineEffectIfAffectedByNoFlasks, "Resonating", true),
        (global::Stat.SoulcordHaveBrutalShrineEffectIfAffectedByNoFlasks, "Brutal", true),
        (global::Stat.SoulcordHaveReplenishingShrineEffectIfAffectedByNoFlasks, "Regen", true),
        (global::Stat.SoulcordHaveImpenetrableShrineEffectIfAffectedByNoFlasks, "Defence", true),
        (global::Stat.SoulcordHaveResistanceShrineEffectIfAffectedByNoFlasks, "Resistance", true),
        (global::Stat.SoulcordHaveShockingShrineEffectIfAffectedByNoFlasks, "Lightning", true),
        (global::Stat.SoulcordHaveChillingShrineEffectIfAffectedByNoFlasks, "Cold", true),
        (global::Stat.SoulcordHaveSkeletonShrineEffectIfAffectedByNoFlasks, "Skeletons", true),
        (global::Stat.SoulcordHaveGloomShrineEffectIfAffectedByNoFlasks, "Gloom", true),
        (global::Stat.SoulcordHaveAccelerationShrineEffectIfAffectedByNoFlasks, "Acceleration", true),
        (global::Stat.SoulcordHaveEchoingShrineEffectIfAffectedByNoFlasks, "Multi", true),
    ];

    static readonly ConditionalWeakTable<Player, Dictionary<ushort, string>> ActiveBuffs = new();
    static readonly ConditionalWeakTable<Player, Dictionary<uint, Dictionary<ushort, string>>>
        ActiveCompanionBuffs = new();

    static bool IsFlagStat(uint key) => key is
        global::Stat.HasShrineEffect or global::Stat.AlwaysCrit or global::Stat.BaseCannotBeDamaged
        or global::Stat.GlobalKnockback or global::Stat.ExtraGore or global::Stat.SkillRepeatCount;

    public static IReadOnlyList<ShrineCatalog.ShrineDefinition> ActiveDefinitions(
        IReadOnlyDictionary<uint, int> stats) => ActiveDefinitions(stats, affectedByFlasks: false);

    public static IReadOnlyList<ShrineCatalog.ShrineDefinition> ActiveDefinitions(
        IReadOnlyDictionary<uint, int> stats, bool affectedByFlasks)
    {
        HashSet<ushort>? seen = null;
        List<ShrineCatalog.ShrineDefinition>? list = null;
        foreach (var (key, shrineId, flaskGated) in Sources)
        {
            if (flaskGated && affectedByFlasks) continue;
            if (stats.GetValueOrDefault(key) <= 0) continue;
            if (ShrineCatalog.Find(shrineId) is not { } def) continue;
            seen ??= [];
            if (!seen.Add(def.BuffRow)) continue;
            (list ??= []).Add(def);
        }
        return list is null ? [] : list;
    }

    public static int EffectiveShrineEffectPct(Func<uint, int> stat, int reservedLifePct = 0,
        MapMods? mapMods = null, bool mapGranted = false) =>
        stat(global::Stat.ShrineBuffEffectOnSelfPlusPct)
        + stat(global::Stat.ShrineBuffEffectOnSelfPlusPctPer5PctMaximumLifeReserved)
            * (Math.Clamp(reservedLifePct, 0, 100) / 5)
        + (mapGranted ? mapMods?.Get(global::Stat.MapShrineGrantedPlayerBuffEffectPlusPct) ?? 0 : 0)
        + (mapMods?.Get(global::Stat.MapPlayerShrineBuffEffectOnSelfPlusPct) ?? 0);

    public static int EffectiveShrineEffectPct(Player player, Func<uint, int> stat, bool mapGranted = false)
    {
        int reservedLifePct = player.Pools.Life > 0
            ? (int)Math.Clamp(global::Game.LifeReservationOf(player).Required * 100L / player.Pools.Life, 0L, 100L)
            : 0;
        return EffectiveShrineEffectPct(stat, reservedLifePct, global::Game.MapModsOf(player), mapGranted);
    }

    /// <summary>Shared evaluator for gear-granted shrine effects (<c>Blunderbore</c>, <c>Soulcord</c> / Screams of
    /// the Desiccated) scaled by <paramref name="effectPercent"/> (<c>The Gull</c> /
    /// <c>shrine_buff_effect_on_self_+% </c>).</summary>
    public static Dictionary<uint, int> AddStatsFor(Dictionary<uint, int> stats, int effectPercent,
        Func<ushort, bool>? skipBuffRow = null, bool affectedByFlasks = false)
    {
        var defs = ActiveDefinitions(stats, affectedByFlasks);
        if (defs.Count == 0) return stats;

        Dictionary<uint, int>? next = null;
        foreach (var def in defs)
        {
            // Do not double-stack the same shrine row when a timed or encounter shrine buff of that row is active.
            if (skipBuffRow?.Invoke(def.BuffRow) == true) continue;
            next ??= new Dictionary<uint, int>(stats);
            foreach (var (key, raw) in def.Stats)
            {
                if (IsFlagStat(key))
                {
                    if (raw != 0) next[key] = Math.Max(next.GetValueOrDefault(key), raw);
                }
                else
                {
                    int scaled = effectPercent == 0
                        ? raw
                        : (int)Math.Clamp((long)raw * Math.Max(0L, 100L + effectPercent) / 100,
                            int.MinValue, int.MaxValue);
                    next[key] = (int)Math.Clamp((long)next.GetValueOrDefault(key) + scaled,
                        int.MinValue, int.MaxValue);
                }
            }
        }
        return next ?? stats;
    }

    public static Dictionary<uint, int> AddStats(Player player, Dictionary<uint, int> stats)
    {
        var defs = ActiveDefinitions(stats);
        if (defs.Count == 0) return stats;
        int effectPercent = EffectiveShrineEffectPct(player, key => stats.GetValueOrDefault(key));
        return AddStatsFor(stats, effectPercent, row => ShrineManager.HasBuff(player, row));
    }

    public static Dictionary<uint, int> AddCompanionStats(CompanionStatContext context, Dictionary<uint, int> stats)
    {
        // Companions do not inherit player-only map shrine modifiers; flask-gated Soulcord entries skip when
        // affected by flasks.
        var defs = ActiveDefinitions(stats, context.AffectedByFlasks);
        if (defs.Count == 0) return stats;
        int effectPercent = EffectiveShrineEffectPct(key => stats.GetValueOrDefault(key));
        return AddStatsFor(stats, effectPercent, context.HasExistingBuff, context.AffectedByFlasks);
    }

    static void SyncEntityBuffs(GameArea area, uint entityId, object syncLock,
        Func<Dictionary<ushort, string>?> getShown, Func<Dictionary<ushort, string>> getOrCreateShown,
        Action? pruneEmpty, IReadOnlyList<ShrineCatalog.ShrineDefinition> desired,
        Func<ushort, bool>? hasExistingBuff)
    {
        ushort[]? currentRows;
        lock (syncLock)
            currentRows = getShown() is { Count: > 0 } existing ? [.. existing.Keys] : null;
        if (desired.Count == 0 && currentRows is null) return;

        // Evaluate external buff-presence predicates completely outside our tracking lock.
        HashSet<ushort>? blockedRows = null;
        if (hasExistingBuff is not null)
        {
            if (currentRows is not null)
                for (int i = 0; i < currentRows.Length; i++)
                    if (hasExistingBuff(currentRows[i]))
                        (blockedRows ??= []).Add(currentRows[i]);
            for (int i = 0; i < desired.Count; i++)
                if (hasExistingBuff(desired[i].BuffRow))
                    (blockedRows ??= []).Add(desired[i].BuffRow);
        }

        List<ushort>? toClear = null;
        List<ushort>? toSet = null;
        lock (syncLock)
        {
            var shown = desired.Count > 0 ? getOrCreateShown() : getShown();
            if (shown is null) return;
            foreach (ushort row in shown.Keys.ToArray())
            {
                bool stillDesired = false;
                for (int i = 0; i < desired.Count; i++)
                    if (desired[i].BuffRow == row) { stillDesired = true; break; }
                if (blockedRows?.Contains(row) == true)
                {
                    // Yield ownership of the buff row to the timed/encounter shrine without clearing its wire icon.
                    shown.Remove(row);
                }
                else if (!stillDesired)
                {
                    shown.Remove(row);
                    (toClear ??= []).Add(row);
                }
            }
            for (int i = 0; i < desired.Count; i++)
            {
                var def = desired[i];
                if (blockedRows?.Contains(def.BuffRow) == true || shown.ContainsKey(def.BuffRow)) continue;
                shown[def.BuffRow] = def.Id;
                (toSet ??= []).Add(def.BuffRow);
            }
            if (shown.Count == 0) pruneEmpty?.Invoke();
        }

        // Apply wire buff mutations outside the tracking lock, symmetric with Cleanup.Dispose().
        if (toClear is not null)
            for (int i = 0; i < toClear.Count; i++)
                area.Buffs.Clear(entityId, toClear[i], entityId);
        if (toSet is not null)
            for (int i = 0; i < toSet.Count; i++)
                area.Buffs.Set(entityId, new(toSet[i], entityId));
    }

    public static Task Tick(Player player)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        var playerStats = global::Game.CharacterPlayerStats(player);
        var desired = ActiveDefinitions(playerStats);
        if (desired.Count == 0 && !ActiveBuffs.TryGetValue(player, out _)) return Task.CompletedTask;
        var shown = ActiveBuffs.GetOrCreateValue(player);
        SyncEntityBuffs(player.Area, player.Id, shown, () => shown, () => shown, pruneEmpty: null, desired,
            row => ShrineManager.HasBuff(player, row));
        return Task.CompletedTask;
    }

    public static void SyncCompanionBuffs(CompanionBuffSync sync)
    {
        if (sync.Owner.Closed || sync.Owner.LeavingArea || sync.EntityId == 0) return;
        var desired = ActiveDefinitions(sync.Stats, sync.AffectedByFlasks);
        if (desired.Count == 0 && !ActiveCompanionBuffs.TryGetValue(sync.Owner, out _)) return;
        var byEntity = ActiveCompanionBuffs.GetOrCreateValue(sync.Owner);
        SyncEntityBuffs(sync.Owner.Area, sync.EntityId, byEntity,
            () => byEntity.TryGetValue(sync.EntityId, out var s) ? s : null,
            () => byEntity.TryGetValue(sync.EntityId, out var s) ? s : byEntity[sync.EntityId] = [],
            () => byEntity.Remove(sync.EntityId),
            desired, sync.HasExistingBuff);
    }

    public static void LeaveArea(Player player)
    {
        if (ActiveBuffs.TryGetValue(player, out var shown))
            lock (shown) shown.Clear();
        ActiveBuffs.Remove(player);
        if (ActiveCompanionBuffs.TryGetValue(player, out var byEntity))
            lock (byEntity) byEntity.Clear();
        ActiveCompanionBuffs.Remove(player);
    }

    /// <summary>Clears tracked wire shrine buffs from live players and companions on module unload.</summary>
    public static IDisposable Lifetime() => new Cleanup();

    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, shown) in ActiveBuffs.ToArray())
            {
                ushort[] rows;
                lock (shown)
                {
                    rows = [.. shown.Keys];
                    shown.Clear();
                }
                if (!player.Closed)
                    foreach (ushort row in rows)
                        player.Area.Buffs.Clear(player.Id, row, player.Id);
            }
            ActiveBuffs.Clear();

            foreach (var (player, byEntity) in ActiveCompanionBuffs.ToArray())
            {
                List<(uint EntityId, ushort Row)> clears = [];
                lock (byEntity)
                {
                    foreach (var (entityId, shown) in byEntity)
                        foreach (ushort row in shown.Keys)
                            clears.Add((entityId, row));
                    byEntity.Clear();
                }
                if (!player.Closed)
                    foreach (var (entityId, row) in clears)
                        player.Area.Buffs.Clear(entityId, row, entityId);
            }
            ActiveCompanionBuffs.Clear();
        }
    }
}

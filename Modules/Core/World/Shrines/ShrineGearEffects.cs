using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Shrines;

/// <summary>
/// Permanent and conditional gear/passive shrine buffs (<c>Blunderbore</c>, <c>Soulcord</c>), scaled by
/// <c>shrine_buff_effect_on_self_+% </c> and reflected on both character stats and the client buff bar.
/// </summary>
public static class ShrineGearEffects
{
    static readonly (uint Stat, string ShrineId)[] Sources =
    [
        (global::Stat.HasUniqueMassiveShrineEffect, "MassiveLesser"),
        (global::Stat.HasUniqueBrutalShrineEffect, "BrutalLesser"),
        (global::Stat.SoulcordHaveMassiveShrineEffectIfAffectedByNoFlasks, "Massive"),
        (global::Stat.SoulcordHaveDiamondShrineEffectIfAffectedByNoFlasks, "Criticals"),
        (global::Stat.SoulcordHaveResonatingShrineEffectIfAffectedByNoFlasks, "Resonating"),
        (global::Stat.SoulcordHaveBrutalShrineEffectIfAffectedByNoFlasks, "Brutal"),
        (global::Stat.SoulcordHaveReplenishingShrineEffectIfAffectedByNoFlasks, "Regen"),
        (global::Stat.SoulcordHaveImpenetrableShrineEffectIfAffectedByNoFlasks, "Defence"),
        (global::Stat.SoulcordHaveResistanceShrineEffectIfAffectedByNoFlasks, "Resistance"),
        (global::Stat.SoulcordHaveShockingShrineEffectIfAffectedByNoFlasks, "Lightning"),
        (global::Stat.SoulcordHaveChillingShrineEffectIfAffectedByNoFlasks, "Cold"),
        (global::Stat.SoulcordHaveSkeletonShrineEffectIfAffectedByNoFlasks, "Skeletons"),
        (global::Stat.SoulcordHaveGloomShrineEffectIfAffectedByNoFlasks, "Gloom"),
        (global::Stat.SoulcordHaveAccelerationShrineEffectIfAffectedByNoFlasks, "Acceleration"),
        (global::Stat.SoulcordHaveEchoingShrineEffectIfAffectedByNoFlasks, "Multi"),
    ];

    static readonly ConditionalWeakTable<Player, Dictionary<ushort, string>> ActiveBuffs = new();
    static readonly ConditionalWeakTable<Player, Dictionary<uint, Dictionary<ushort, string>>> ActiveCompanionBuffs = new();

    static bool IsFlagStat(uint key) => key is
        global::Stat.HasShrineEffect or global::Stat.AlwaysCrit or global::Stat.BaseCannotBeDamaged
        or global::Stat.GlobalKnockback or global::Stat.ExtraGore or global::Stat.SkillRepeatCount;

    public static IReadOnlyList<ShrineCatalog.ShrineDefinition> ActiveDefinitions(IReadOnlyDictionary<uint, int> stats)
    {
        HashSet<ushort>? seen = null;
        List<ShrineCatalog.ShrineDefinition>? list = null;
        foreach (var (key, shrineId) in Sources)
        {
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
        + stat(global::Stat.ShrineBuffEffectOnSelfPlusPctPer5PctMaximumLifeReserved) * (Math.Clamp(reservedLifePct, 0, 100) / 5)
        + (mapGranted ? mapMods?.Get(global::Stat.MapShrineGrantedPlayerBuffEffectPlusPct) ?? 0 : 0)
        + (mapMods?.Get(global::Stat.MapPlayerShrineBuffEffectOnSelfPlusPct) ?? 0);

    public static int EffectiveShrineEffectPct(Player player, Func<uint, int> stat, bool mapGranted = false)
    {
        int reservedLifePct = player.Pools.Life > 0
            ? (int)Math.Clamp(global::Game.LifeReservationOf(player).Required * 100L / player.Pools.Life, 0L, 100L)
            : 0;
        return EffectiveShrineEffectPct(stat, reservedLifePct, global::Game.MapModsOf(player), mapGranted);
    }

    /// <summary>Shared evaluator for gear-granted shrine effects (<c>Blunderbore</c>, <c>Soulcord</c> / Screams of the Desiccated)
    /// scaled by <paramref name="effectPercent"/> (<c>The Gull</c> / <c>shrine_buff_effect_on_self_+% </c>).</summary>
    public static Dictionary<uint, int> AddStatsFor(Dictionary<uint, int> stats, int effectPercent,
        Func<ushort, bool>? skipBuffRow = null)
    {
        var defs = ActiveDefinitions(stats);
        if (defs.Count == 0) return stats;

        Dictionary<uint, int>? next = null;
        foreach (var def in defs)
        {
            // Do not double-stack the same shrine row when a timed or encounter shrine buff of that row is already active.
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
                        : (int)Math.Clamp((long)raw * Math.Max(0L, 100L + effectPercent) / 100, int.MinValue, int.MaxValue);
                    next[key] = (int)Math.Clamp((long)next.GetValueOrDefault(key) + scaled, int.MinValue, int.MaxValue);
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
        // Companions never use flasks and do not inherit player-only map shrine modifiers.
        if (context.AffectedByFlasks) return stats;
        var defs = ActiveDefinitions(stats);
        if (defs.Count == 0) return stats;
        int effectPercent = EffectiveShrineEffectPct(key => stats.GetValueOrDefault(key));
        return AddStatsFor(stats, effectPercent, context.HasExistingBuff);
    }

    static void SyncEntityBuffs(GameArea area, uint entityId, Dictionary<ushort, string> shown,
        IReadOnlyList<ShrineCatalog.ShrineDefinition> desired, Func<ushort, bool>? hasExistingBuff)
    {
        foreach (ushort row in shown.Keys.ToArray())
        {
            bool stillDesired = false;
            for (int i = 0; i < desired.Count; i++)
                if (desired[i].BuffRow == row) { stillDesired = true; break; }
            if (hasExistingBuff?.Invoke(row) == true)
            {
                // Yield ownership of the buff row to the timed/encounter shrine without clearing its wire icon.
                shown.Remove(row);
            }
            else if (!stillDesired)
            {
                shown.Remove(row);
                area.Buffs.Clear(entityId, row, entityId);
            }
        }
        for (int i = 0; i < desired.Count; i++)
        {
            var def = desired[i];
            if (hasExistingBuff?.Invoke(def.BuffRow) == true || shown.ContainsKey(def.BuffRow)) continue;
            shown[def.BuffRow] = def.Id;
            area.Buffs.Set(entityId, new(def.BuffRow, entityId));
        }
    }

    public static Task Tick(Player player)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        var playerStats = global::Game.CharacterPlayerStats(player);
        var desired = ActiveDefinitions(playerStats);
        if (desired.Count == 0 && !ActiveBuffs.TryGetValue(player, out _)) return Task.CompletedTask;
        var shown = ActiveBuffs.GetOrCreateValue(player);
        if (desired.Count == 0 && shown.Count == 0) return Task.CompletedTask;
        SyncEntityBuffs(player.Area, player.Id, shown, desired, row => ShrineManager.HasBuff(player, row));
        return Task.CompletedTask;
    }

    public static void SyncCompanionBuffs(CompanionBuffSync sync)
    {
        if (sync.Owner.Closed || sync.Owner.LeavingArea || sync.EntityId == 0) return;
        var desired = ActiveDefinitions(sync.Stats);
        if (desired.Count == 0 && !ActiveCompanionBuffs.TryGetValue(sync.Owner, out _)) return;
        var byEntity = ActiveCompanionBuffs.GetOrCreateValue(sync.Owner);
        if (desired.Count == 0 && !byEntity.ContainsKey(sync.EntityId)) return;
        if (!byEntity.TryGetValue(sync.EntityId, out var shown))
            byEntity[sync.EntityId] = shown = [];
        SyncEntityBuffs(sync.Owner.Area, sync.EntityId, shown, desired, sync.HasExistingBuff);
        if (shown.Count == 0) byEntity.Remove(sync.EntityId);
    }

    public static void LeaveArea(Player player)
    {
        ActiveBuffs.Remove(player);
        ActiveCompanionBuffs.Remove(player);
    }
}

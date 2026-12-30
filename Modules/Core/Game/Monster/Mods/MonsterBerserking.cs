using GameServer.Core.World;

public static partial class Game
{
    const string MonsterBerserkingStatsKey = "monster_berserking";
    public const string BerserkingModId = "MonsterModBerserker";

    /// <summary>"Berserking" (MonsterModBerserker) enrages as Life is lost: each of the mod row's stats is the
    /// rolled value
    /// × the share of maximum Life missing, the whole value with none left (wiki "List of monster prefix mods"). The
    /// module holds these stats back from the spawn effects. Once every recovery tick (about 0.5 s).</summary>
    public static void StepMonsterBerserkingLocked(GameArea area, AreaFrames? frames,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)> living)
    {
        if (MonsterModRolls.Mods.ById(BerserkingModId) is not { } mod) return;
        for (int i = 0; i < living.Count; i++)
        {
            var (id, m) = living[i];
            // A charge publishes its own movement speed while it runs, so the growth waits for its end.
            if (m.Dead || m.Life == 0 || m.MaxLife == 0 || m.Walk.ChargesThrough || !m.Mods.HeldBack) continue;
            GrowMonsterBerserkingLocked(area, frames, id, m, mod, m.MaxLife - Math.Min(m.Life, m.MaxLife));
        }
    }

    // A slain monster has lost all its Life, however few hits that took: what it does on death takes the whole growth,
    // though the step above skips the dead. Its death cleanup calls this, whether or not a corpse or death skills
    // follow.
    internal static void GrowSlainMonsterBerserking(GameArea area, uint id, SpawnedMonster m)
    {
        if (!m.Dead || m.MaxLife == 0 || !m.Mods.HeldBack || MonsterModRolls.Mods.ById(BerserkingModId) is not { } mod)
            return;
        // Nothing is sent for the dead, so no frames are passed.
        GrowMonsterBerserkingLocked(area, null, id, m, mod, m.MaxLife);
        // The death's skills are built at once, ahead of the next stats phase.
        m.RebuildStats();
    }

    static void GrowMonsterBerserkingLocked(GameArea area, AreaFrames? frames, uint id, SpawnedMonster m,
        ModCatalog.Mod mod, long lost)
    {
        var mods = m.Mods.Mods;
        for (int j = 0; j < mods.Count; j++)
        {
            if (mods[j].Hash != mod.Hash) continue;
            var values = mods[j].Values;
            int count = Math.Min(mod.Stats.Count, values.Count), granted = 0;
            var held = m.TemporaryStats.GetValueOrDefault(MonsterBerserkingStatsKey);
            bool same = true;
            for (int k = 0; k < count; k++)
                if ((int)(values[k] * lost / m.MaxLife) is int value and not 0)
                {
                    granted++;
                    same &= held?.GetValueOrDefault(BerserkingStat(mod.Stats[k].Id)) == value;
                }
            // Most ticks change nothing, so nothing is built for them.
            if (same && granted == (held?.Count ?? 0)) break;
            var stats = new Dictionary<uint, int>(granted);
            for (int k = 0; k < count; k++)
                if ((int)(values[k] * lost / m.MaxLife) is int value and not 0)
                    stats[BerserkingStat(mod.Stats[k].Id)] = value;
            SetMonsterBerserkingLocked(area, frames, id, m, stats);
            break;
        }
    }

    /// <summary>What Berserking has added to <paramref name="stat"/> so far: the mods' own effects leave it
    /// out.</summary>
    public static int MonsterBerserkingStat(SpawnedMonster m, uint stat) =>
        m.TemporaryStats.GetValueOrDefault(MonsterBerserkingStatsKey)?.GetValueOrDefault(stat) ?? 0;

    /// <summary>The mods' effects with what Berserking has grown so far in the walk speed and size, for writing
    /// them to a
    /// living monster again.</summary>
    public static MonsterModEffects WithBerserking(SpawnedMonster m, MonsterModEffects effects) => effects
        .Plus(Stat.BaseMovementVelocityPlusPct, MonsterBerserkingStat(m, Stat.BaseMovementVelocityPlusPct))
        .Plus(Stat.BaseActorScalePlusPct, MonsterBerserkingStat(m, Stat.BaseActorScalePlusPct));

    // A skill's hit is built from the monster's stats when it is used and takes its temporary stats again when it
    // lands,
    // so the damage is held as the stat that only the landing and damage over time read.
    static uint BerserkingStat(uint stat) => stat == Stat.DamagePlusPct ? MonsterModEffects.FightDamagePlusPct : stat;

    // Union of Souls writes the same client stat, with its growth added. A Soul Eater keeps its soul size: Berserking
    // must not shrink it back to the soulless size.
    internal static int BerserkingScale(GameArea area, SpawnedMonster m, MonsterModEffects effects) =>
        MonsterSoulEaterSize(m) is { } size ? size
            : m.TemporaryStats.ContainsKey(UnionOfSoulsKey)
                && UnionOfSoulsAreas.TryGetValue(area, out var packs)
                && packs.TryGetValue(m.PackId, out var pack)
                    ? UnionOfSoulsScale(m.Mods.Effects.Plus(Stat.BaseActorScalePlusPct,
                        MonsterBerserkingStat(m, Stat.BaseActorScalePlusPct)), pack.Deaths)
                : effects.ActorScalePct;

    static void SetMonsterBerserkingLocked(GameArea area, AreaFrames? frames, uint id, SpawnedMonster m,
        Dictionary<uint, int> stats)
    {
        int movement = m.Effects.MovementPct, scale = BerserkingScale(area, m, m.Effects);
        if (stats.Count == 0) m.RemoveTemporaryStats(MonsterBerserkingStatsKey);
        else m.SetTemporaryStats(MonsterBerserkingStatsKey, stats);
        m.AfterStatsRebuild((_, after) =>
        {
            if (m.Dead || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), m)) return;
            // The walk and swing follow the new speeds; the client takes the size from its stats.
            SyncMonsterStatEffectsChange(area, frames, id, m, movement, after);
            if (BerserkingScale(area, m, after) is var size && size != scale)
                area.Stats.Set(id, Stat.ActorScalePlusPct, size);
        });
    }
}

using GameServer.Core.World;

public static partial class Game
{
    const string MonsterBerserkingStatsKey = "monster_berserking";

    /// <summary>"Berserking" (MonsterModBerserker) enrages as Life is lost: each of the mod row's stats is the rolled value
    /// × the share of maximum Life missing, the whole value with none left (wiki "List of monster prefix mods"). The mod
    /// pool leaves these stats out of the spawn effects. Once every recovery tick (about 0.5 s).</summary>
    public static void StepMonsterBerserkingLocked(GameArea area, AreaFrames? frames,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)> living)
    {
        if (MonsterModRolls.Mods.ById("MonsterModBerserker") is not { } mod) return;
        for (int i = 0; i < living.Count; i++)
        {
            var (id, m) = living[i];
            if (m.Dead || m.Life == 0 || m.MaxLife == 0) continue;
            var mods = m.Mods.Mods;
            for (int j = 0; j < mods.Count; j++)
            {
                if (mods[j].Hash != mod.Hash) continue;
                long lost = m.MaxLife - Math.Min(m.Life, m.MaxLife);
                var stats = new Dictionary<uint, int>();
                for (int k = 0; k < mod.Stats.Count && k < mods[j].Values.Count; k++)
                    if ((int)(mods[j].Values[k] * lost / m.MaxLife) is int value and not 0) stats[mod.Stats[k].Id] = value;
                SetMonsterBerserkingLocked(area, frames, id, m, stats);
                break;
            }
        }
    }

    // Union of Souls writes the same client stat, with its growth added.
    static int BerserkingScale(SpawnedMonster m, MonsterModEffects effects) =>
        m.TemporaryStats.ContainsKey(UnionOfSoulsKey) ? UnionOfSoulsScale(effects, stacks: 0) : effects.ActorScalePct;

    static void SetMonsterBerserkingLocked(GameArea area, AreaFrames? frames, uint id, SpawnedMonster m,
        Dictionary<uint, int> stats)
    {
        var held = m.TemporaryStats.GetValueOrDefault(MonsterBerserkingStatsKey);
        if ((held?.Count ?? 0) == stats.Count && stats.All(s => held!.GetValueOrDefault(s.Key) == s.Value)) return;
        int movement = m.Effects.MovementPct, scale = BerserkingScale(m, m.Effects);
        if (stats.Count == 0) m.RemoveTemporaryStats(MonsterBerserkingStatsKey);
        else m.SetTemporaryStats(MonsterBerserkingStatsKey, stats);
        m.AfterStatsRebuild((_, after) =>
        {
            if (m.Dead || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), m)) return;
            // The walk and swing follow the new speeds; the client takes the size from its stats.
            SyncMonsterStatEffectsChange(area, frames, id, m, movement, after);
            if (BerserkingScale(m, after) is var size && size != scale) area.Stats.Set(id, Stat.ActorScalePlusPct, size);
        });
    }
}

public static partial class Game
{
    // Use shrine templates that live on the monster itself and have supported stat consumers. A permanent Divine
    // Shrine would make the boss invulnerable, and daemon shrines need a different lifetime from a stat buff.
    public static MonsterModSet RollMonsterShrineBuffs(MonsterModSet mods, int count, Random random)
    {
        var held = mods.ShrineBuffRows ?? [];
        var pool = ShrineCatalog.Standard
            .Where(s => s.Id is "Criticals" or "Regen" or "Massive" or "Defence" or "Resistance" or "Gloom")
            .Select(s => s.Monster).OfType<ShrineCatalog.MonsterBuff>().Where(b => !held.Contains(b.BuffRow)).ToArray();
        count = Math.Min(count, pool.Length);
        if (count <= 0) return mods;
        var rows = new List<ushort>(held);
        var stats = new Dictionary<uint, int>(mods.Effects.Ids);
        for (int i = 0; i < count; i++)
        {
            int pick = random.Next(i, pool.Length);
            (pool[i], pool[pick]) = (pool[pick], pool[i]);
            rows.Add(pool[i].BuffRow);
            foreach (var (key, value) in pool[i].Stats)
                stats[key] = key == Stat.HasShrineEffect ? Math.Max(stats.GetValueOrDefault(key), value)
                    : stats.GetValueOrDefault(key) + value;
        }
        return mods with { Effects = new MonsterModEffects(stats), ShrineBuffRows = rows };
    }
}

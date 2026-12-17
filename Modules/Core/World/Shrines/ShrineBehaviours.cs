using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using static Game;

namespace GameServer.Modules.Shrines;

/// <summary>
/// The pre-activation effect of a shrine whose Shrines row names guard packs (<c>MonsterPacks</c>): it brings those
/// monsters at the area's level through the monsters' own spawn path and puts the shrine's monster buff
/// (<c>Monster_ShrineBuffsKey</c>) on each of them. The standard map shrines name no packs, so it is not added for them;
/// the boss and influence shrines (the apparition scarab's, the Conquerors') get it from
/// <see cref="ShrineRegistry.Before"/> as soon as they can spawn.
/// <para>The guards are the shrine's own: they stay when it is claimed, while its pre-activation effects end.</para>
/// </summary>
sealed class GuardedPacksEffect : IShrineEffect
{
    public Task OnSpawn(ShrineContext ctx, ShrineInstance shrine) =>
        shrine.Definition.GuardPacks.Count == 0 ? Task.CompletedTask : SpawnGuards(ctx.Player, shrine);

    static async Task SpawnGuards(Player player, ShrineInstance shrine)
    {
        try
        {
            byte level = ShrineManager.AreaLevel(player);
            var created = new List<string>(shrine.Definition.GuardPacks.Count);
            bool auraOwned = shrine.Before.Any(e => e is MonsterAuraEffect);
            int buffed = 0;
            foreach (var pack in shrine.Definition.GuardPacks)
            {
                int count = AreaRng(player).Next(Math.Max(1, pack.MinCount), Math.Max(pack.MinCount, pack.MaxCount) + 1);
                bool rollBoss = pack.BossMonsterSpawnChance > 0 && pack.BossMonsterVarieties.Count > 0;
                int bosses = rollBoss && AreaRng(player).Next(100) < pack.BossMonsterSpawnChance ? Math.Max(0, pack.BossMonsterCount) : 0;
                int total = count + bosses;
                int made = 0;
                for (int i = 0; i < count; i++)
                {
                    if (Roll(pack.Monsters, AreaRng(player)) is not { Supported: true } variety) break;
                    var (x, y) = Around(shrine.At.X, shrine.At.Y, i, total);
                    uint guard = await SpawnMonster(player, variety, level,
                        MonsterRarity.Normal, x, y, alone: false, log: false);
                    if (guard == 0) break;
                    made++;
                    if (!auraOwned && shrine.Definition.Monster is { } monsterBuff
                        && await GuardBuff(player, guard, monsterBuff))
                        buffed++;
                }
                for (int i = 0; i < bosses; i++)
                {
                    int bossRow = pack.BossMonsterVarieties[AreaRng(player).Next(pack.BossMonsterVarieties.Count)];
                    if (Monsters.Find(bossRow.ToString()) is not { Supported: true } variety) continue;
                    var (x, y) = Around(shrine.At.X, shrine.At.Y, count + i, total);
                    uint guard = await SpawnMonster(player, variety, level,
                        MonsterRarity.Normal, x, y, alone: false, log: false);
                    if (guard == 0) continue;
                    made++;
                    if (!auraOwned && shrine.Definition.Monster is { } monsterBuff
                        && await GuardBuff(player, guard, monsterBuff))
                        buffed++;
                }
                created.Add($"{pack.Id} × {made}");
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} shrine {shrine.Definition.Id} at {shrine.At} guards, level {level}: " +
                string.Join(", ", created) +
                (shrine.Definition.Monster is { } buff ? $"; shrine buff {buff.Template} (row {buff.BuffRow}) on {buffed}" : ""));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] shrine {shrine.Definition.Id} guards failed: {ex}");
        }
    }

    /// <summary>The shrine's monster buff on one of its guards: the BuffDefinitions row the Shrines row names, and its
    /// BuffTemplates values as the monster's effects. <see cref="SpawnedMonster.EncounterStats"/> is where a monster's buff
    /// stats are read, keyed by stat name: the client key is a Stats row + 1, so the name comes back from Stats.</summary>
    static async Task<bool> GuardBuff(Player player, uint guard, ShrineCatalog.MonsterBuff buff)
    {
        var stats = new Dictionary<uint, int>();
        foreach (var (key, value) in buff.Stats)
            if (key >= 1 && key <= Stats.Names.Count) stats[key] = stats.GetValueOrDefault(key) + value;
        ushort instance;
        if (!player.Area.Monsters.TryGetValue(guard, out var monster)) return false;
        instance = player.NextBuff++;
        if (stats.Count > 0) monster.EncounterStats = stats;
        player.Area.Buffs.Set(guard, new(buff.BuffRow, guard));
        await Task.CompletedTask;
        return true;
    }

    /// <summary>One of a pack's varieties: its MonsterPackEntries rows by their weight.</summary>
    static MonsterCatalog.Variety? Roll(IReadOnlyList<(ushort Variety, int Weight)> monsters, Random random)
    {
        int total = monsters.Sum(m => Math.Max(0, m.Weight));
        if (monsters.Count == 0 || total <= 0) return null;
        int roll = random.Next(total);
        foreach (var (variety, weight) in monsters)
            if ((roll -= Math.Max(0, weight)) < 0) return Monsters.Find(variety.ToString());
        return Monsters.Find(monsters[^1].Variety.ToString());
    }

    /// <summary>Where guard <paramref name="index"/> of a pack stands: evenly around the shrine, on a ring just outside
    /// its object size, alternating radii so the guards do not stack.</summary>
    static (int X, int Y) Around(int x, int y, int index, int count)
    {
        double angle = Math.PI * 2 * index / Math.Max(1, count);
        int radius = ShrinePlacement.ObjectSize + 1 + index % 3;
        return (x + (int)Math.Round(Math.Cos(angle) * radius), y + (int)Math.Round(Math.Sin(angle) * radius));
    }
}

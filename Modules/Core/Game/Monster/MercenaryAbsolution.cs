using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryAbsolutionEffect = 11990;
    const int MercenaryAbsolutionSentinel = 5632;
    const ushort MercenaryAbsolutionBuff = 1868;

    sealed record MercenaryAbsolutionMark(GameArea Area, uint Id, SpawnedMonster Source, double Until);
    static readonly RuleTable<GolemState.Golem, MercenaryAbsolutionMark> MercenaryAbsolutionMarks = new();
    static readonly RuleTable<SpawnedMonster, Queue<(Player Player, (int X, int Y) At)>> MercenaryAbsolutionDeaths = new();

    internal static void RemoveMercenaryAbsolutionOnUnload()
    {
        foreach (var (target, mark) in MercenaryAbsolutionMarks.ToArray())
        {
            void Remove(GameArea world) => world.Buffs.Clear(target.Id, MercenaryAbsolutionBuff, mark.Id);
            if (mark.Area.Driven && !mark.Area.Owned) mark.Area.Defer(Remove);
            else Remove(mark.Area);
        }
        MercenaryAbsolutionMarks.Clear();
        MercenaryAbsolutionDeaths.Clear();
    }

    static void MarkMercenaryAbsolutionVictim(Player player, uint id, SpawnedMonster source, GolemState.Golem target, double now)
    {
        if (!source.Hostile || !source.CanFight(player) || MonsterDamageSuppressed(source, now)
            || !MonsterSummonerCurrentLocked(player, id, source) || target.Monster.Rarity == MonsterRarity.Unique) return;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryAbsolutionEffect, source.Level).Stats;
        double duration = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => source.Effects[key], key => stats.GetValueOrDefault(key));
        if (duration <= 0) return;
        if (MercenaryAbsolutionMarks.TryGetValue(target, out var prior) && prior.Id != id)
            prior.Area.Buffs.Clear(target.Id, MercenaryAbsolutionBuff, prior.Id);
        MercenaryAbsolutionMarks.AddOrUpdate(target, new(player.Area, id, source, now + duration));
        player.Area.Buffs.Set(target.Id, new(MercenaryAbsolutionBuff, id, U68: Buff.Seconds(duration)));
    }

    static void ResolveMercenaryAbsolutionDeath(Player player, GolemState.Golem target, double now, bool killed)
    {
        if (!MercenaryAbsolutionMarks.TryGetValue(target, out var mark)) return;
        MercenaryAbsolutionMarks.Remove(target);
        mark.Area.Buffs.Clear(target.Id, MercenaryAbsolutionBuff, mark.Id);
        if (!killed || now >= mark.Until || target.Monster.CorpseConsumed || target.Monster.Ailments.Shattered
            || !ReferenceEquals(player.Area, mark.Area) || !MonsterSummonerCurrentLocked(player, mark.Id, mark.Source))
            return;

        bool running = MercenaryAbsolutionDeaths.TryGetValue(mark.Source, out var queue);
        queue ??= MercenaryAbsolutionDeaths.GetValue(mark.Source, _ => new());
        queue.Enqueue((player, target.Monster.Walk.Position(now)));
        if (!running) SendAfter(player, 0, () => RaiseMercenaryAbsolutionSentinels(mark, queue));
    }

    static async Task RaiseMercenaryAbsolutionSentinels(MercenaryAbsolutionMark mark,
        Queue<(Player Player, (int X, int Y) At)> queue)
    {
        try
        {
            while (queue.TryDequeue(out var death))
            {
                var player = death.Player;
                bool Current() => ReferenceEquals(player.Area, mark.Area) && mark.Source.Hostile
                    && MonsterSummonerCurrentLocked(player, mark.Id, mark.Source);
                if (!Current()) continue;
                var stats = GolemData.Skill(SkillsFor(player), MercenaryAbsolutionEffect, mark.Source.Level).Stats;
                int Get(uint stat) => stats.GetValueOrDefault(stat);
                int limit = Get(Stat.BaseMaxNumberOfAbsolutionSentinels);
                double lifetime = SkillDurationModifiers.Seconds(Get(Stat.BaseSecondarySkillEffectDuration),
                    stat => mark.Source.Effects[stat], Get);
                if (limit <= 0 || lifetime <= 0) continue;

                double now = AreaTime(player);
                var sentinels = mark.Area.Monsters.Concat(mark.Area.DormantMonsters)
                    .Where(pair => pair.Value.SummonerId == mark.Id && pair.Value.Variety?.Row == MercenaryAbsolutionSentinel
                        && !pair.Value.Dead && pair.Value.Life > 0 && pair.Value.ExpiresAt > now)
                    .OrderBy(pair => pair.Value.ExpiresAt).ThenBy(pair => pair.Key).ToArray();
                if (sentinels.Length >= limit)
                {
                    var (id, sentinel) = sentinels[0];
                    sentinel.ExpiresAt = now + lifetime;
                    sentinel.Life = sentinel.MaxLife;
                    await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, sentinel.Life), "Absolution sentinel refreshed");
                }
                else
                {
                    var summon = new SkillCatalog.MonsterSummonInfo(MercenaryAbsolutionSentinel, 1, 0, true, 0, 0)
                    {
                        Limit = limit, Lifetime = lifetime, DamageMorePct = Get(Stat.ActiveSkillMinionDamagePlusPctFinal),
                        DiesWithParent = true, DiesWhenParentDeleted = true,
                    };
                    await MonsterSummon(player, mark.Id, mark.Source, summon, death.At);
                }
            }
        }
        finally { MercenaryAbsolutionDeaths.Remove(mark.Source); }
    }
}

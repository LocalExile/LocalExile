using System.Runtime.CompilerServices;
using static Game;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Shrines;

/// <summary>Each aura owns its contribution. Overlapping copies of one shrine buff do not stack.</summary>
sealed class MonsterAuraEffect : IShrineEffect
{
    static readonly ConditionalWeakTable<SpawnedMonster, Dictionary<ushort, HashSet<MonsterAuraEffect>>> Owners = new();
    // The maximum life before the first aura and the one the auras produced: a ratio of the truncated value cannot return it.
    sealed class Memo { public uint Original, Produced; public int Scale; public bool Exact; }
    static readonly ConditionalWeakTable<SpawnedMonster, Memo> Memos = new();
    readonly Dictionary<uint, SpawnedMonster> affected = [];
    static string Key(ushort row) => $"Shrine/{row}";

    public Task OnNearbyMonsterEnter(ShrineContext ctx, ShrineInstance shrine, uint monster)
    {
        if (shrine.Definition.Monster is not { } buff) return Task.CompletedTask;
        if (affected.ContainsKey(monster) || !ctx.Player.Area.Monsters.TryGetValue(monster, out var m) || m.Dead)
            return Task.CompletedTask;
        affected[monster] = m;
        var owners = Owners.GetOrCreateValue(m);
        if (!owners.TryGetValue(buff.BuffRow, out var sources)) owners[buff.BuffRow] = sources = [];
        sources.Add(this);
        if (sources.Count > 1) return Task.CompletedTask;
        var stats = buff.Stats.Where(s => s.Key >= 1 && s.Key <= Stats.Names.Count)
            .GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.Sum(s => s.Value));
        ctx.Player.Area.Buffs.Set(monster, new(buff.BuffRow, shrine.ObjectId));
        Change(ctx.Player, monster, m, () => m.SetTemporaryStats(Key(buff.BuffRow), stats));
        return Task.CompletedTask;
    }

    public Task OnNearbyMonsterLeave(ShrineContext ctx, ShrineInstance shrine, uint monster)
    {
        if (affected.Remove(monster, out var m) && shrine.Definition.Monster is { } buff
            && Owners.TryGetValue(m, out var owners) && owners.TryGetValue(buff.BuffRow, out var sources))
        {
            sources.Remove(this);
            if (sources.Count == 0)
            {
                owners.Remove(buff.BuffRow);
                ctx.Player.Area.Buffs.ClearRow(monster, buff.BuffRow);
                Change(ctx.Player, monster, m, () => m.RemoveTemporaryStats(Key(buff.BuffRow)));
            }
        }
        return Task.CompletedTask;
    }

    // Its maximum life follows the aura's stats from the frame they are built in (SpawnedMonster.AfterStatsRebuild).
    static void Change(Player player, uint id, SpawnedMonster monster, Action change)
    {
        var world = player.Instance.World;
        var area = player.Area;
        var was = monster.Effects;
        uint baseline = monster.MaxLife;
        change();
        monster.AfterStatsRebuild((_, effects) =>
        {
            if (monster.Dead || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster)) return;
            int before = was.MaxLife(100000);
            uint oldLife = monster.MaxLife;
            int after = effects.MaxLife(100000);
            uint maximum = RebuiltMonsterMaximum(baseline, was, effects, monster.LifeConvertedToShield);
            bool last = !Owners.TryGetValue(monster, out var owners) || owners.Count == 0;
            // An external source (Torment, Legion) moved the maximum since the auras did: the memo's baseline is
            // no longer the pre-aura maximum, so it never restores exactly. The ratio is the honest answer;
            // the memo is kept for bookkeeping only. A fresh memo is created only when no aura is on
            // the monster yet, which is the one case whose baseline is the pre-aura maximum.
            if (!Memos.TryGetValue(monster, out var memo))
            {
                memo = new() { Original = baseline, Produced = baseline, Scale = before, Exact = true };
                Memos.AddOrUpdate(monster, memo);
            }
            else if (memo.Produced != baseline)
            {
                // The baseline moved by more than aura rounding drift (an external source: Torment, Legion):
                // the memo's baseline is no longer the pre-aura maximum, so it never restores exactly.
                memo = new() { Original = baseline, Produced = baseline, Scale = before, Exact = false };
                Memos.AddOrUpdate(monster, memo);
            }
            if (was[Stat.BaseMaximumLife] != effects[Stat.BaseMaximumLife]) memo.Exact = false;
            if (memo.Exact)
                maximum = (uint)Math.Clamp((long)memo.Original * after / Math.Max(1, memo.Scale), 1, uint.MaxValue);
            memo.Produced = maximum;
            if (last) Memos.Remove(monster);
            monster.MaxLife = maximum;
            monster.Life = MapHarbinger.LifeForMaximum(player, id, maximum)
                ?? (uint)Math.Clamp(Math.Ceiling(monster.Life * (double)maximum / Math.Max(1, oldLife)), 0, maximum);
            var stats = new List<(uint, int)> { (Stat.MaximumLife, (int)Math.Min(int.MaxValue, maximum)) };
            if (Stat.ActorScalePlusPct is var scale) stats.Add((scale, effects.ActorScalePct));
            if (!ReferenceEquals(player.Instance.World, world) || monster.Dead) return;
            SetStats(player, id, stats);
            area.Life.Changed(id, InstanceProtocol.LifeReasonHit);
            if (!MapTorment.RefreshMark(player, id, monster) && world.MonsterOrigins.TryGetValue(id, out var origin))
            {
                var kept = (origin.Object.Stats ?? []).Where(s => s.Key != Stat.MaximumLife && s.Key != Stat.ActorScalePlusPct);
                world.MonsterOrigins[id] = origin with { Object = origin.Object with { Stats = [.. kept, .. stats] } };
            }
        });
    }

    public async Task OnActivation(ShrineContext ctx, ShrineInstance shrine)
    {
        foreach (uint id in affected.Keys.ToArray()) await OnNearbyMonsterLeave(ctx, shrine, id);
    }
    public Task OnMapUnload(ShrineContext ctx, ShrineInstance shrine) => OnActivation(ctx, shrine);
}

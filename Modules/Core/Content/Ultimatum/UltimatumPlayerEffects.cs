using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    readonly object playerEffectOwner = new();

    async Task PlayerEffects(Player p, Live live)
    {
        var view = views.GetValue(p, _ => new());
        bool enabled = Active(p, live) && live.Run.Current is UltimatumRun.Stage.Choosing
            or UltimatumRun.Stage.Building or UltimatumRun.Stage.Fighting;
        ushort[] hashes = enabled ? [.. live.Run.Active] : [];
        if (view.Effects.SequenceEqual(hashes)) return;
        var buffs = hashes.SelectMany(UltimatumTables.PlayerBuffs).ToArray();
        var stats = new Dictionary<uint, int>();
        foreach (var buff in buffs)
            foreach (var (key, value) in buff.Stats) stats[key] = stats.GetValueOrDefault(key) + value;
        if (p.Frames.Area is { } area)
            area.SetStatBuff(new(p.Id), playerEffectOwner, stats);
        var rows = buffs.Select(b => b.Row).ToHashSet();
        foreach (ushort row in view.Buffs.Except(rows))
            p.Area.Buffs.Clear(p.Id, row, p.Id);
        foreach (var buff in buffs)
            p.Area.Buffs.Set(p.Id, new(buff.Row, p.Id, Values: [.. buff.Stats.Select(s => unchecked((uint)s.Value))]));
        view.Buffs.Clear(); view.Buffs.UnionWith(rows); view.Effects = hashes;
        await Task.CompletedTask;
    }

    void ClearPlayerEffects(Player p)
    {
        if (!views.TryGetValue(p, out var view)) return;
        p.Frames.Area?.RemoveStatBuff(new(p.Id), playerEffectOwner);
        foreach (ushort row in view.Buffs) p.Area.Buffs.Clear(p.Id, row, p.Id);
        view.Buffs.Clear(); view.Effects = [];
    }
}

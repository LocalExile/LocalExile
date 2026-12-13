using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    readonly object playerEffectOwner = new();

    public static int Vulnerability(double elapsed) => (int)Math.Clamp(Math.Floor(Math.Max(0, elapsed)) * 2, 0, 50);
    public static bool DamageDisabled(double elapsed) => elapsed >= 8 && (elapsed - 8) % 8 < 2;

    static void AddPlayerBuff(Player p, Dictionary<uint, int> stats, UltimatumTables.PlayerBuff buff)
    {
        foreach (var (key, value) in buff.Stats)
        {
            // Treat lightning paid on skill use as damage from this modifier.
            // Scale its contribution only, before combining it with other sources.
            int amount = key == Stat.SelfLightningDamageOnSkillUsePctManaSpentOnCost
                ? (int)(value * ModifierDamageFactor(p)) : value;
            stats[key] = stats.GetValueOrDefault(key) + amount;
        }
    }

    async Task PlayerEffects(Player p, Live live)
    {
        var view = views.GetValue(p, _ => new());
        bool enabled = Active(p, live) && live.Run.Current is UltimatumRun.Stage.Choosing
            or UltimatumRun.Stage.Building or UltimatumRun.Stage.Fighting;
        if (!enabled) p.Area.Buffs.Clear(p.Id, BuffRows.Find("ultimatum_ruin"), p.Id);
        ushort[] hashes = enabled ? [.. live.Run.Active] : [];
        double now = AreaTime(p);
        var buffs = new List<UltimatumTables.PlayerBuff>();
        int dynamicPhase = 0;
        bool disabled = false;
        foreach (ushort hash in hashes)
        {
            live.EffectsAt.TryAdd(hash, now);
            double elapsed = Math.Max(0, now - live.EffectsAt[hash]);
            string? id = UltimatumTables.Find(hash)?.Id;
            foreach (var buff in UltimatumTables.PlayerBuffs(hash))
            {
                if (id == "PlayerDebuffIncreasingVulnerability")
                {
                    int value = Vulnerability(elapsed);
                    dynamicPhase += value * 2;
                    buffs.Add(buff with { Stats = new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPct] = value } });
                }
                else buffs.Add(buff);
            }
            if (id == "PlayerDebuffUltimatumDealNoDamageFor2SecondEvery8Seconds")
            {
                disabled = DamageDisabled(elapsed);
                if (disabled) dynamicPhase++;
            }
            if (id == "PlayerDebuffUltimatumLoseChargesEverySecond" && live.Run.Current == UltimatumRun.Stage.Fighting)
            {
                int losses = live.Party.TakeChargeLosses(CharacterName(p), elapsed);
                if (losses > 0)
                    foreach (var type in new[] { ChargeType.Power, ChargeType.Frenzy, ChargeType.Endurance })
                        ChargesOf(p).Enqueue(new ChargeEvent.Grant(type, -losses, "Ultimatum charge loss"));
            }
        }
        if (view.Effects.SequenceEqual(hashes) && view.DynamicPhase == dynamicPhase) return;
        if (enabled) ShowRuin(p, live); // A replacement module restores the count even before the next hit.
        var stats = new Dictionary<uint, int>();
        foreach (var buff in buffs) AddPlayerBuff(p, stats, buff);
        if (disabled) { stats[Stat.BaseDealNoDamage] = 1; stats[Stat.MinionsDealNoDamage] = 1; }
        if (p.Frames.Area is { } area)
            area.SetStatBuff(new(p.Id), playerEffectOwner, stats);
        var rows = buffs.Select(b => b.Row).ToHashSet();
        foreach (ushort row in view.Buffs.Except(rows))
            p.Area.Buffs.Clear(p.Id, row, p.Id);
        foreach (var buff in buffs)
            p.Area.Buffs.Set(p.Id, new(buff.Row, p.Id, Values: [.. buff.Stats.Select(s => unchecked((uint)s.Value))]));
        view.Buffs.Clear(); view.Buffs.UnionWith(rows); view.Effects = hashes; view.DynamicPhase = dynamicPhase;
        await Task.CompletedTask;
    }

    void ClearPlayerEffects(Player p)
    {
        if (!views.TryGetValue(p, out var view)) return;
        p.Frames.Area?.RemoveStatBuff(new(p.Id), playerEffectOwner);
        p.Area.Buffs.Clear(p.Id, BuffRows.Find("ultimatum_ruin"), p.Id);
        foreach (ushort row in view.Buffs) p.Area.Buffs.Clear(p.Id, row, p.Id);
        view.Buffs.Clear(); view.Effects = []; view.DynamicPhase = -1;
    }
}

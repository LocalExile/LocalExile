using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    readonly object playerEffectOwner = new();
    readonly object enemyAuraProjectionOwner = new();
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, TrialEnemyAuraProjection> trialEnemyAuraProjections = new();
    sealed class TrialEnemyAuraProjection { public GameArea? Area; public int Value; }

    public static int Vulnerability(double elapsed) => (int)Math.Clamp(Math.Floor(Math.Max(0, elapsed)) * 2, 0, 50);
    public static bool DamageDisabled(double elapsed) => elapsed >= 8 && (elapsed - 8) % 8 < 2;

    static void AddPlayerBuff(Player p, Dictionary<uint, int> stats, UltimatumTables.PlayerBuff buff)
    {
        foreach (var (key, value) in buff.Stats)
        {
            if (key == Stat.BaseAuraSkillsAffectingAlliesAlsoAffectEnemies) continue;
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
            double since;
            lock (live.Checkpoint)
            {
                live.EffectsAt.TryAdd(hash, now);
                since = live.EffectsAt[hash];
            }
            double elapsed = Math.Max(0, now - since);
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
                int losses;
                lock (live.Checkpoint) losses = live.Party.TakeChargeLosses(CharacterName(p), elapsed);
                if (losses > 0)
                    foreach (var type in new[] { ChargeType.Power, ChargeType.Frenzy, ChargeType.Endurance })
                        ChargesOf(p).Enqueue(new ChargeEvent.Grant(type, -losses, "Ultimatum charge loss"));
            }
        }
        int enemyAuraProjection = live.Run.Current == UltimatumRun.Stage.Fighting
            ? buffs.Sum(b => b.Stats.GetValueOrDefault(Stat.BaseAuraSkillsAffectingAlliesAlsoAffectEnemies)) : 0;
        SetTrialEnemyAuraProjection(p, enemyAuraProjection);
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

    void SetTrialEnemyAuraProjection(Player p, int value)
    {
        if (value == 0 && !trialEnemyAuraProjections.TryGetValue(p, out _)) return;
        var current = trialEnemyAuraProjections.GetOrCreateValue(p);
        var area = p.Frames.Area;
        if (current.Area == area && current.Value == value) return;
        if (current.Area is { } previous && current.Value != 0)
            previous.RemoveStatBuff(new(p.Id), enemyAuraProjectionOwner);
        current.Area = area;
        current.Value = value;
        if (area is not null && value != 0)
            area.SetStatBuff(new(p.Id), enemyAuraProjectionOwner,
                new Dictionary<uint, int> { [Stat.BaseAuraSkillsAffectingAlliesAlsoAffectEnemies] = value });
    }

    void ClearPlayerEffects(Player p)
    {
        SetTrialEnemyAuraProjection(p, 0);
        if (!views.TryGetValue(p, out var view)) return;
        p.Frames.Area?.RemoveStatBuff(new(p.Id), playerEffectOwner);
        p.Area.Buffs.Clear(p.Id, BuffRows.Find("ultimatum_ruin"), p.Id);
        foreach (ushort row in view.Buffs) p.Area.Buffs.Clear(p.Id, row, p.Id);
        view.Buffs.Clear(); view.Effects = []; view.DynamicPhase = -1;
    }
}

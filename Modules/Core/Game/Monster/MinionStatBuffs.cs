using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    sealed record MinionStatBuff(object Owner, ushort Row, uint Caster, IReadOnlyDictionary<uint, int> Stats, double Until);
    sealed class MinionStatBuffSet
    {
        public readonly List<MinionStatBuff> Active = [];
        public Dictionary<uint, int> Combined = [];
        public readonly HashSet<(ushort Row, uint Caster)> CombinedRows = [];
        public int Revision;
        public double Last = double.NaN, Carry;
    }
    static readonly RuleTable<GolemState.Golem, MinionStatBuffSet> MinionStatBuffSets = new();

    /// <summary>A timed stat buff on a summoned actor. Sources remain independent; a non-stacking row contributes once.</summary>
    public static void AddMinionStatBuff(Player player, GolemState.Golem minion, object owner, ushort row, uint caster,
        IReadOnlyDictionary<uint, int> stats, double seconds)
    {
        if (seconds <= 0 || minion.Monster.Dead || minion.Monster.Life == 0) return;
        var set = MinionStatBuffSets.GetOrCreateValue(minion);
        double now = AreaTime(player);
        if (set.Active.FirstOrDefault(b => ReferenceEquals(b.Owner, owner) && b.Row == row) is { } held
            && Math.Abs(held.Until - (now + seconds)) < .00001 && SameStats(held.Stats, stats)) return;
        set.Active.RemoveAll(b => ReferenceEquals(b.Owner, owner) && b.Row == row || b.Until <= now);
        set.Active.Add(new(owner, row, caster, stats, now + seconds));
        if (double.IsNaN(set.Last)) set.Last = now;
        RebuildMinionStatBuffs(player, minion, set);
    }

    public static void RemoveMinionStatBuffs(Player player, GolemState.Golem minion, object owner)
    {
        if (!MinionStatBuffSets.TryGetValue(minion, out var set)) return;
        if (set.Active.RemoveAll(b => ReferenceEquals(b.Owner, owner)) > 0) RebuildMinionStatBuffs(player, minion, set);
    }

    static void RebuildMinionStatBuffs(Player player, GolemState.Golem minion, MinionStatBuffSet set)
    {
        var rows = set.Active.GroupBy(b => b.Row).Select(group => group.MaxBy(b => b.Until)!).ToArray();
        foreach (var (row, caster) in set.CombinedRows) player.Area.Buffs.Clear(minion.Id, row, caster);
        set.CombinedRows.Clear();
        var combined = new Dictionary<uint, int>();
        foreach (var buff in rows)
        {
            foreach (var (key, value) in buff.Stats) combined[key] = ActorScale.Saturate((long)combined.GetValueOrDefault(key) + value);
            player.Area.Buffs.Set(minion.Id, BuffRows.Spec(buff.Row, buff.Caster, buff.Stats, buff.Until - AreaTime(player)));
            set.CombinedRows.Add((buff.Row, buff.Caster));
        }
        if (SameStats(set.Combined, combined)) return;
        set.Combined = combined; set.Revision++;
    }

    static void TickMinionStatBuffs(Player player, double now)
    {
        foreach (var minion in player.Golems.All.Values.Concat(player.Reservations.Fighters.Values).Concat(player.Summons.Fighters.Values))
        {
            if (!MinionStatBuffSets.TryGetValue(minion, out var set)) continue;
            double from = double.IsNaN(set.Last) ? now : set.Last;
            set.Last = now;
            var m = minion.Monster;
            if (m.Dead || m.Life == 0) { MinionStatBuffSets.Remove(minion); continue; }
            if (!player.Paused && now > from && !m.Invulnerable && !m.DamageImmune && m.Effects[Stat.BaseCannotBeDamaged] == 0
                && minion.Definition.Kind is not ("Agony" or "SkitterCold" or "SkitterLightning" or "SkitterFire"))
            {
                double total = set.Carry;
                foreach (var buff in set.Active.GroupBy(b => b.Row).Select(group => group.MaxBy(b => b.Until)!))
                {
                    double seconds = Math.Max(0, Math.Min(now, buff.Until) - from);
                    if (seconds <= 0) continue;
                    foreach (var type in new[] { DamageType.Physical, DamageType.Fire })
                    {
                        if (type == DamageType.Fire && GolemElementalImmune(minion)) continue;
                        double raw = PercentageDegenerationPerMinute(buff.Stats, type, m.MaxLife, minion.ShieldPool.Maximum) / 60;
                        double taken = raw * MinionGroundDamageTaken(player, minion, type, now) * seconds;
                        if (type == DamageType.Fire)
                        {
                            if (m.Effects[Stat.BaseElementalDamageHeals] != 0)
                            { RecoverMinionElementalDamageAsLife(m, (long)taken); continue; }
                        }
                        total += taken;
                    }
                }
                int damage = (int)Math.Min(int.MaxValue, Math.Floor(total)); set.Carry = total - damage;
                int life = minion.ShieldPool.Damage(damage, false, now);
                m.Life = (uint)Math.Max(0, (long)m.Life - life);
                if (life > 0) MinionHeldAtOneLife(player, minion, now);
                if (damage > 0) player.Minions.OutputQueue.Add(new([], "Timed buff damages minion", minion.Id, m, PlayerMinions.OutputKind.Life));
                if (m.Life == 0) GolemDieLocked(player, minion, now);
            }
            if (set.Active.RemoveAll(b => b.Until <= now) > 0) RebuildMinionStatBuffs(player, minion, set);
        }
    }
}

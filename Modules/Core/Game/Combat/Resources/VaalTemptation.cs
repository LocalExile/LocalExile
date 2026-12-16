using GameServer.Core.World;

internal sealed class VaalTemptationState
{
    internal const ushort BuffRow = 1135;
    internal sealed record Snapshot((ushort Skill, double Seconds, int PerMinute)[] Stacks, double[] DamageCarry);

    readonly List<(ushort Tag, ushort Skill, double Start, double End, int PerMinute)> stacks = [];
    ushort tag;
    internal readonly double[] DamageCarry = new double[5];
    internal bool Active => stacks.Count != 0;

    internal VaalTemptationState() { }

    internal VaalTemptationState(Player player, Snapshot value, double now)
    {
        value.DamageCarry.CopyTo(DamageCarry, 0);
        foreach (var stack in value.Stacks)
            Add(player, stack.Skill, now, stack.Seconds, stack.PerMinute);
    }

    internal void Add(Player player, ushort skill, double now, double seconds, int perMinute)
    {
        if (seconds <= 0 || perMinute <= 0) return;
        stacks.Add((++tag, skill, now, now + seconds, perMinute));
        player.Area.Buffs.Set(player.Id, new(BuffRow, player.Id, skill, Values: [(uint)perMinute],
            U68: Buff.Seconds(seconds), Tag: tag));
    }

    internal void Take(Player player, double from, double now, DamagePacket split, Span<double> damage)
    {
        // Each stack can start or expire inside a different guard window.
        damage.Clear();
        for (int i = stacks.Count - 1; i >= 0; i--)
        {
            var stack = stacks[i];
            double first = Math.Max(from, stack.Start), last = Math.Min(now, stack.End);
            if (first < last)
                foreach (var type in DamageTypes.ConversionOrder)
                    if (split[type].Min > 0)
                        damage[(int)type] += stack.PerMinute * split[type].Min
                            * Game.GuardDamageOverTime(player, type).Seconds(first, last) / 60d;
            if (stack.End > now) continue;
            player.Area.Buffs.Clear(player.Id, BuffRow, player.Id, tag: stack.Tag);
            stacks.RemoveAt(i);
        }
    }

    internal Snapshot? Capture(double now) => Active
        ? new([.. stacks.Where(s => s.End > now).Select(s => (s.Skill, s.End - now, s.PerMinute))], [.. DamageCarry])
        : null;

    internal void Clear(Player player)
    {
        foreach (var stack in stacks)
            player.Area.Buffs.Clear(player.Id, BuffRow, player.Id, tag: stack.Tag);
        stacks.Clear();
        Array.Clear(DamageCarry);
    }
}

public static partial class Game
{
    internal static void StartVaalTemptation(Player player, ushort skill, double now, double seconds, int perMinute)
    {
        var effects = ResourceEffectsOf(player);
        if (ResourceEffectsCurrent(player, effects))
            (effects.Temptation ??= new()).Add(player, skill, now, seconds, perMinute);
    }

    static void AdvanceVaalTemptationLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (player.ResourceEffectsState is not ResourceEffectsState { Temptation: { Active: true } state } effects
            || !ResourceEffectsCurrent(player, effects)) return;
        int Get(uint key) => stats.GetValueOrDefault(key);
        var split = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(DamageType.Physical, 1, 1), Get);
        Span<double> amounts = stackalloc double[5];
        state.Take(player, from, now, split, amounts);
        if (!InGracePeriod(player) && !InTown(player) && !player.Immune && !HardcoreProgressBlocked(player)
            && Get(Stat.BaseCannotBeDamaged) == 0)
        {
            var immune = PlayerImmunities(player, stats);
            var reduction = PlayerDamageReduction(player, stats, hit: false);
            int life = 0;
            foreach (var type in DamageTypes.ConversionOrder)
            {
                int slot = (int)type;
                if (amounts[slot] <= 0 || immune.Contains(type)) continue;
                int loss = TakeSelfDotComponent(player, type, amounts[slot], now, stats, Get, reduction,
                    ref state.DamageCarry[slot], ref player.NonChaosDotBypassCarry);
                life = ActorScale.Saturate((long)life + loss);
            }
            life = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, life, now, stats);
            RecordRechargeLifeDamage(player, life, now, stats);
            player.PlayerLife = VaalImmortalCallLife(player, (uint)Math.Max(0, (long)player.PlayerLife - life), now);
            if (player.PlayerLife == 0)
            {
                state.Clear(player);
                player.InvalidateIncomingHits();
                RecordHardcoreDeath(player);
            }
        }
        if (!state.Active) effects.Temptation = null;
    }
}

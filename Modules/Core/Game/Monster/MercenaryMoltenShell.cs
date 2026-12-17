using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryMoltenShell = 1578;
    const ushort MercenaryMoltenShellBuff = 114, MercenaryMoltenShellArmour = 115;
    const string MercenaryMoltenShellStats = "mercenary Molten Shell";
    static readonly RuleTable<SpawnedMonster, MercenaryShell> MercenaryMoltenShells = new();

    sealed class MercenaryShell(uint id, GameArea area, ushort skill, int armour, int percent, double until)
    {
        public readonly uint Id = id;
        public readonly GameArea Area = area;
        public readonly ushort Skill = skill;
        public readonly int Armour = armour, Percent = percent;
        public readonly double Until = until;
        public int Remaining, InitialRemaining;
        public AreaTimer? Timer;
    }

    internal static void StartMercenaryMoltenShell(Player player, uint id, SpawnedMonster caster, ushort skill,
        IReadOnlyDictionary<uint, int> own)
    {
        int Own(uint stat) => own.GetValueOrDefault(stat);
        var area = player.Area;
        double now = AreaTime(player);
        double duration = GuardDuration(Own(Stat.BaseSkillEffectDuration), key => caster.Effects[key], Own);
        int percent = Math.Clamp(Own(Stat.MoltenShellDamageAbsorbedPct), 0, 100);
        if (duration <= 0 || percent == 0) return;
        ClearMercenaryMoltenShell(area, caster);

        long selfEffect = Math.Max(0L, 100L + caster.Effects[Stat.BuffEffectOnSelfPlusPct]
            + Own(Stat.SkillBuffEffectPlusPct));
        int armour = ActorScale.Saturate(Own(Stat.BasePhysicalDamageReductionRating) * selfEffect / 100);
        if (armour != 0)
            caster.SetTemporaryStats(MercenaryMoltenShellStats,
                new Dictionary<uint, int> { [Stat.BasePhysicalDamageReductionRating] = armour });
        // The area normally rebuilds dirty stats on the next frame. This pool snapshots the new armour now.
        caster.RebuildStats();
        int currentArmour = caster.Effects.Armour(Monsters.BaseArmour(caster.Variety, caster.Level) ?? 0);
        int remaining = (int)Math.Min(Own(Stat.MoltenShellMaxDamageAbsorbed),
            (long)currentArmour * Own(Stat.MoltenShellDamageAbsorbLimitPctOfArmour) / 100);
        var shell = new MercenaryShell(id, area, skill, armour, percent, now + duration)
        {
            Remaining = remaining, InitialRemaining = remaining,
        };
        MercenaryMoltenShells.Add(caster, shell);
        if (armour != 0)
            area.Buffs.Set(id, new(MercenaryMoltenShellArmour, id, skill,
                Values: [unchecked((uint)armour), 0, 0], U68: Buff.Seconds(duration)));
        PresentMercenaryMoltenShell(area, shell, now);
        shell.Timer = area.Timers.After(area.Frame, AreaDelayFrames(duration), _ =>
        {
            if (MercenaryMoltenShells.TryGetValue(caster, out var current) && ReferenceEquals(current, shell))
                ClearMercenaryMoltenShell(area, caster);
        }, source: CombatLifetime);
    }

    static void PresentMercenaryMoltenShell(GameArea area, MercenaryShell shell, double now)
    {
        uint remaining = (uint)Math.Max(0, shell.Remaining);
        area.Buffs.Set(shell.Id, new(MercenaryMoltenShellBuff, shell.Id, shell.Skill,
            U68: Buff.Seconds(shell.Until - now),
            Stacks: (ushort)Math.Min(ushort.MaxValue, remaining),
            List: [remaining, (uint)Math.Max(0, shell.InitialRemaining), (uint)Math.Clamp(shell.Percent, 0, 100), 0, 0],
            KeepInstance: true));
    }

    internal static void RemoveMercenaryMoltenShellsOnUnload()
    {
        foreach (var (caster, shell) in MercenaryMoltenShells.ToArray())
        {
            shell.Timer?.Cancel();
            caster.RemoveTemporaryStats(MercenaryMoltenShellStats);
            void Remove(GameArea world)
            {
                world.Buffs.Clear(shell.Id, MercenaryMoltenShellBuff, shell.Id);
                if (shell.Armour != 0) world.Buffs.Clear(shell.Id, MercenaryMoltenShellArmour, shell.Id);
            }
            if (shell.Area.Driven && !shell.Area.Owned) shell.Area.Defer(Remove);
            else Remove(shell.Area);
        }
        MercenaryMoltenShells.Clear();
    }

    static void ClearMercenaryMoltenShell(GameArea area, SpawnedMonster caster)
    {
        if (!MercenaryMoltenShells.TryGetValue(caster, out var shell)) return;
        MercenaryMoltenShells.Remove(caster);
        shell.Timer?.Cancel();
        caster.RemoveTemporaryStats(MercenaryMoltenShellStats);
        caster.RebuildStats();
        area.Buffs.Clear(shell.Id, MercenaryMoltenShellBuff, shell.Id);
        if (shell.Armour != 0) area.Buffs.Clear(shell.Id, MercenaryMoltenShellArmour, shell.Id);
    }

    static int AbsorbMercenaryMoltenShell(GameArea area, SpawnedMonster target, int damage, ref int chaos, double now)
    {
        if (damage <= 0 || !MercenaryMoltenShells.TryGetValue(target, out var shell)) return damage;
        if (now >= shell.Until)
        {
            ClearMercenaryMoltenShell(area, target);
            return damage;
        }
        int absorbed = (int)Math.Min(shell.Remaining, (long)damage * shell.Percent / 100);
        if (absorbed == 0) return damage;
        shell.Remaining -= absorbed;
        if (shell.Remaining == 0) ClearMercenaryMoltenShell(area, target);
        else PresentMercenaryMoltenShell(area, shell, now);
        int left = damage - absorbed;
        chaos = (int)((long)chaos * left / damage);
        return left;
    }
}

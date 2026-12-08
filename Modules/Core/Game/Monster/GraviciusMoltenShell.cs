using GameServer.Core.World;
using static Game;
using static Program;

public static partial class MonsterSkills
{
    internal const int GraviciusMoltenShell = 1583;
    const int GraviciusRow = 1402;
    const ushort FireShieldBuff = 113;
    static readonly RuleTable<SpawnedMonster, FireShield> FireShields = new();

    internal sealed class FireShield(int threshold, double until, ushort tag)
    {
        public readonly ushort Tag = tag;
        public double Prevented { get; private set; }
        public bool Add(double now, double physical)
        {
            if (now >= until || Prevented >= threshold || physical <= 0) return false;
            Prevented += physical;
            return Prevented >= threshold;
        }

        public bool Active(double now) => now < until && Prevented < threshold;
    }

    internal static bool IsGraviciusShield(SpawnedMonster monster, int? effect) =>
        monster.Variety?.Row == GraviciusRow && effect == GraviciusMoltenShell;

    static void ArmGraviciusShield(Player player, SpawnedMonster monster, MonsterSkillUse use, ushort tag, double until)
    {
        if (use.Stats.GetValueOrDefault(Stat.FireShieldDamageThreshold) is not (> 0 and var threshold)) return;
        if (FireShields.TryGetValue(monster, out var previous))
            ClearGraviciusShield(player, monster, previous);
        FireShields.GetValue(monster, _ => new(threshold, until, tag));
    }

    static void ClearGraviciusShield(Player player, SpawnedMonster monster, FireShield shell)
    {
        FireShields.Remove(monster);
        if (!MonsterBuffs.TryGetValue(monster, out var buffs)) return;
        buffs.Active.RemoveAll(buff => buff.Buff == shell.Tag);
        monster.BuffStats = Sum(buffs.Active.Select(buff => buff.Stats));
        player.Area.Buffs.Clear(monster.ObjectId, FireShieldBuff, monster.ObjectId, tag: shell.Tag);
    }

    internal static bool HasGraviciusShield(SpawnedMonster monster, double now) =>
        FireShields.TryGetValue(monster, out var shell) && shell.Active(now);

    internal static void RecordGraviciusBlock(Player player, SpawnedMonster monster, DamagePacket hit, double now)
    {
        if (monster.Invulnerable || monster.Dead || !FireShields.TryGetValue(monster, out var shell) || !shell.Active(now)) return;
        var physical = hit[DamageType.Physical];
        if (physical.Max <= 0) return;
        double rolled = DamagePacket.Of(DamageType.Physical, physical.Min, physical.Max)
            .Roll(AreaRng(player))[DamageType.Physical].Min;
        RecordGraviciusPrevention(player, monster, shell, rolled, now);
    }

    internal static void RecordGraviciusArmour(Player player, SpawnedMonster monster, DamagePacket hit, HitTakenRules rules,
        double multiplier, double now)
    {
        if (monster.Invulnerable || monster.Dead || !FireShields.TryGetValue(monster, out var shell) || !shell.Active(now)) return;
        double physical = hit[DamageType.Physical].Min;
        if (physical <= 0) return;
        double prevented = GraviciusArmourPrevented(monster, physical, rules, now);
        RecordGraviciusPrevention(player, monster, shell, prevented * multiplier, now);
    }

    static void RecordGraviciusPrevention(Player player, SpawnedMonster monster, FireShield shell, double prevented, double now)
    {
        if (!shell.Add(now, prevented)) return;
        ClearGraviciusShield(player, monster, shell);
        var stats = GolemData.Skill(SkillsFor(player), GraviciusMoltenShell, monster.Level).Stats;
        int max = stats.GetValueOrDefault(Stat.SpellMaximumBaseFireDamage);
        if (max <= 0) return;
        int min = Math.Clamp(stats.GetValueOrDefault(Stat.SpellMinimumBaseFireDamage), 0, max);
        double radius = 15 * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d)
            * monster.Effects.AreaScaleFactor;
        var attack = new MonsterAttack(0, 0, radius, monster.Mods.Effects.Hit(DamagePacket.Of(DamageType.Fire, min, max)))
        {
            Effect = GraviciusMoltenShell, Spell = true,
        };
        double minionFactor = Math.Max(0, 1 + stats.GetValueOrDefault(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d);
        var instance = player.Instance;
        var at = monster.Walk.Position(now);
        ProjectilesFor(player).Enqueue(async () =>
        {
            foreach (var peer in instance.Presence.PlayersExcept(player.Id).Prepend(player))
                await ArenaHazards.Hit(peer, monster.ObjectId, monster, attack, pos => Dist(pos, at) <= radius,
                    () => ReferenceEquals(peer.Instance, instance) && monster is { Dead: false, Life: > 0 }, minionFactor);
        });
    }
}

public static partial class Game
{
    internal static double GraviciusArmourPrevented(SpawnedMonster monster, double physical, HitTakenRules rules, double now)
    {
        if (!MonsterArmourEnabled || physical <= 0 || rules.IgnorePhysicalReduction) return 0;
        double flat = HitMitigation.PhysicalReduction(Monsters, monster, physical,
            monster.Effects.PhysicalReduction - CrushReduction(monster, now), armourEnabled: false, now);
        double total = MonsterPhysicalReduction(monster, physical, now);
        return Math.Max(0,
            PhysicalAfterReduction(physical, flat, false, rules.OverwhelmPhysicalReduction)
            - PhysicalAfterReduction(physical, total, false, rules.OverwhelmPhysicalReduction));
    }
}

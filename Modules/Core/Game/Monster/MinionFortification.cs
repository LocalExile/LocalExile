using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const ushort FortificationBuffRow = 1943;
    static readonly RuleTable<GolemState.Golem, FortificationSession> MinionFortification = new();
    static readonly RuleTable<SpawnedMonster, FortificationSession> EnemyFortification = new();
    static volatile bool AnyEnemyFortification;

    static int MonsterAddedMaxFortification(SpawnedMonster monster) =>
        monster.Effects[FortificationState.MaximumStat] + monster.Effects[Stat.MaxFortificationPlus1Per5] / 5;

    public static FortificationState.Value EnemyFortificationAt(SpawnedMonster monster, double now)
    {
        int added = MonsterAddedMaxFortification(monster);
        return AnyEnemyFortification && double.IsFinite(now) && EnemyFortification.TryGetValue(monster, out var state)
            ? state.Read(now, added, 0, 0)
            : new(0, 0, FortificationState.Maximum(added), null);
    }

    public static FortificationState.Value CompanionFortificationAtLocked(Player player, SpawnedMonster monster, double now)
    {
        int added = MonsterAddedMaxFortification(monster);
        uint exclude = player.Companion is { } comp && ReferenceEquals(comp.Monster, monster) ? comp.EntityId : monster.ObjectId;
        var ally = MinionAllyFortificationLocked(player, null, monster.Walk.Position(now), now, excludeEntityId: exclude);
        int floor = ally.KingmakerFortify;
        int minimumOverride = ally.ChampionFortification;
        if (EnemyFortification.TryGetValue(monster, out var state))
            return state.Read(now, added, floor, minimumOverride);
        int maximum = FortificationState.Maximum(added);
        int current = (int)Math.Clamp(Math.Max(Math.Min(Math.Max(0, floor), maximum), minimumOverride), 0, int.MaxValue);
        return new(current, Math.Max(Math.Max(0, floor), minimumOverride), Math.Max(maximum, minimumOverride), null);
    }

    public static double EnemyFortificationHitFactor(SpawnedMonster monster, double now) =>
        AnyEnemyFortification && double.IsFinite(now) && EnemyFortification.TryGetValue(monster, out var state)
            ? state.Read(now, MonsterAddedMaxFortification(monster), 0, 0).HitDamageFactor : 1;

    public static double CompanionFortificationHitFactorLocked(Player player, SpawnedMonster monster, double now) =>
        CompanionFortificationAtLocked(player, monster, now).HitDamageFactor;

    static void EnemyFortifyOnHitLocked(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        DamagePacket damage, uint targetMaximumLife, MonsterRarity targetRarity, double now)
    {
        if (attack.Spell || attack.Ranged || attack.Secondary || (!monster.Hostile && !monster.IsAlliedCompanion) || monster.Dead || monster.Life == 0) return;
        int chance = attack.FortifyOnMeleeHitPct + monster.Effects[Stat.ChanceToFortifyOnMeleeHitPlusPct];
        int duration = monster.IsAlliedCompanion && attack.Effect is int effect
            ? NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), effect, monster.Level),
                FortificationSession.DirectMeleeHitDurationMilliseconds) : attack.FortifyOnMeleeHitMilliseconds;
        if (chance <= 0 && duration <= 0 && monster.Effects[FortificationSession.OnMeleeHit] == 0) return;
        AnyEnemyFortification = true;
        var state = EnemyFortification.GetOrCreateValue(monster);
        int Get(uint key) => key switch
        {
            FortificationSession.ChanceOnMeleeHit => chance,
            FortificationSession.DirectMeleeHitDurationMilliseconds when duration > 0 => duration,
            _ => monster.Effects[key],
        };
        if (!state.Hit(now, RawFortificationDamage(damage, false, 100), targetMaximumLife, targetRarity,
                Get, player.IncomingHitRandom)) return;
        var value = state.Read(now);
        if (value.Current > 0 && value.LatestExpiry is double expires)
            player.Area.Buffs.Set(id, new(FortificationBuffRow, id, U68: Buff.Seconds(expires - now), Stacks: (ushort)value.Current));
    }

    static void MinionFortifyOnHitLocked(Player player, GolemState.Golem fighter, SpawnedMonster target, DamagePacket rolled,
        IReadOnlyDictionary<uint, int> skill, double now, Random random)
    {
        var effects = fighter.Monster.Effects;
        int Get(uint stat) => effects[stat] + GolemStat(skill, stat);
        if (Get(FortificationSession.OnMeleeHit) == 0 && Get(FortificationSession.ChanceOnMeleeHit) <= 0
            && Get(FortificationSession.DirectMeleeHitDurationMilliseconds) <= 0) return;
        var session = MinionFortification.GetOrCreateValue(fighter);
        if (session.Hit(now, RawFortificationDamage(rolled, critical: false, 100), AilmentThresholdOf(target), target.Rarity, Get, random))
            MinionFortificationAt(player, fighter, now);
    }

    static double MinionFortificationHitFactor(Player player, GolemState.Golem fighter, double now)
    {
        int shared = MinionFortificationStacksLocked(player, fighter, fighter.Monster.Walk.Position(now), now);
        return Math.Min(MinionFortificationAt(player, fighter, now), Math.Max(0, 1 - shared / 100d));
    }

    static double MinionFortificationAt(Player player, GolemState.Golem fighter, double now)
    {
        if (!MinionFortification.TryGetValue(fighter, out var session)) return 1;
        var value = session.Read(now);
        if (session.PresentedRevision != session.Revision)
        {
            if (value.Current > 0 && value.LatestExpiry is double expires)
                player.Area.Buffs.Set(fighter.Id, new(FortificationBuffRow, fighter.Id,
                    U68: Buff.Seconds(expires - now), Stacks: (ushort)Math.Min(ushort.MaxValue, value.Current)));
            else player.Area.Buffs.Clear(fighter.Id, FortificationBuffRow, fighter.Id);
            SetStats(player, fighter.Id, [(Stat.CurrentFortification, value.Current), (Stat.HasFortification, value.Current > 0 ? 1 : 0)]);
            session.PresentedRevision = session.Revision;
        }
        return value.HitDamageFactor;
    }
}

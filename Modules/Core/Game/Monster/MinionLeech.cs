using GameServer.Core.World;

public static partial class Game
{
    sealed class MinionLifeLeech
    {
        public readonly LeechRecoveryState Timed = new();
        public double Carry;
    }

    static readonly RuleTable<GolemState.Golem, MinionLifeLeech> MinionLifeLeeches = new();
    static readonly RuleTable<GolemState.Golem, LeechRecoveryState> MinionShieldLeeches = new();

    static SpawnedMonster? VampiricMinionAt(Player player, LinkSkills.Link link, double now) =>
        link.EffectId == "VampiricLink" && now < LinkEndAt(link) && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
        && player.Area.Monsters.GetValueOrDefault(link.Target) is { Dead: false, Life: > 0 } monster
        && (player.Minions.Owns(link.Target, monster)
            || (player.Companion is { } comp && comp.EntityId == link.Target && ReferenceEquals(comp.Monster, monster)))
            ? monster : null;

    static bool HasVampiricRecipient(Player player, double now)
    {
        foreach (var link in player.Links.All)
            if (VampiricPlayerAt(player, link, now) is not null || VampiricMinionAt(player, link, now) is not null) return true;
        return false;
    }

    sealed class VampiricLeechCarry { public double Life; }
    static readonly RuleTable<SpawnedMonster, VampiricLeechCarry> VampiricLeechCarries = new();

    static double MinionLifeRecoveryMultiplier(SpawnedMonster monster) =>
        Math.Max(0, 1 + monster.Effects[Stat.LifeRecoveryRatePlusPct] / 100d);

    static bool RecoverVampiricRecipients(Player player, double recovery, double now, bool overTime = false)
    {
        bool redirected = false;
        foreach (var link in player.Links.All)
        {
            if (VampiricPlayerAt(player, link, now) is { } peer)
            {
                RecoverVampiricPlayer(peer, link, recovery, overTime);
                redirected = true;
                continue;
            }
            if (VampiricMinionAt(player, link, now) is not { } monster) continue;
            redirected = true;
            if (monster.Effects[Stat.CannotRecoverLife] != 0) continue;
            var carry = VampiricLeechCarries.GetOrCreateValue(monster);
            uint life = RecoveryPool.Advance(monster.Life, monster.MaxLife,
                overTime ? recovery * MinionLifeRecoveryMultiplier(monster) : recovery, ref carry.Life);
            if (life == monster.Life) continue;
            monster.Life = life;
            if (life == monster.MaxLife && OwnedFighter(player, link.Target) is { } fighter)
                ClearMinionLifeLeechOnFullLocked(player, fighter, now);
            if (player.Companion is { } comp && comp.EntityId == link.Target)
                player.Area.Life.Set(link.Target, AreaLife.LifePool, life);
            else
                player.Minions.OutputQueue.Add(new([], null, link.Target, monster, PlayerMinions.OutputKind.Life));
        }
        return redirected;
    }

    static void GrantMinionLifeLeech(Player player, GolemState.Golem minion, SpawnedMonster target, DamagePacket coefficients,
        DamagePacket mitigated, int damage, double now, int extraPermyriad, bool instant)
    {
        var monster = minion.Monster;
        if ((ReferenceEquals(coefficients, DamagePacket.Empty) && extraPermyriad <= 0) || monster.Life >= monster.MaxLife
            || target.Effects[Stat.CannotHaveLifeLeechedFrom] != 0 || target.Effects[Stat.MapMonstersCannotBeLeechedFrom] != 0) return;
        double amount = MinionLeechAmount(coefficients, mitigated, damage) + damage * (extraPermyriad / 10_000d);
        if (amount <= 0) return;
        double maximumInstance = monster.MaxLife * LeechLimits.BaseInstancePercent / 100d;
        if (instant)
        {
            var effects = monster.Effects;
            long recovered = (long)Math.Min(amount, maximumInstance);
            if (recovered <= 0 || monster.Dead || monster.Life == 0 || !GolemCurrent(player, minion)
                || effects[Stat.CannotRecoverLife] != 0 || effects[Stat.CannotLeech] != 0
                || effects[Stat.BaseCannotLeech] != 0 || effects[Stat.CannotLeechLife] != 0
                || effects[Stat.BaseCannotLeechLife] != 0) return;
            monster.Life = (uint)Math.Min(monster.MaxLife, monster.Life + recovered);
            if (monster.Life == monster.MaxLife) ClearMinionLifeLeechOnFullLocked(player, minion, now);
            player.Minions.OutputQueue.Add(new([], null, minion.Id, monster, PlayerMinions.OutputKind.Life));
            return;
        }
        var leech = MinionLifeLeeches.GetOrCreateValue(minion);
        leech.Timed.Configure(now, new(MinionLeechSpeed(monster), MinionLifeLeechCap(player, minion, now), 1));
        leech.Timed.Grant(now, amount, monster.MaxLife, maximumInstance);
    }

    static double MinionLeechAmount(DamagePacket coefficients, DamagePacket mitigated, int damage) =>
        mitigated.MinTotal > 0 ? mitigated.Components.Sum(part => part.Range.Min * coefficients[part.Type].Min)
            * damage / mitigated.MinTotal / 10_000d : 0;

    static bool MinionShieldLeeching(GolemState.Golem minion, double now) =>
        !minion.ShieldPool.Full && MinionShieldLeeches.TryGetValue(minion, out var leech) && leech.Active(now);

    static double MinionShieldLeechDamageFactor(GolemState.Golem minion, GolemState.Ability ability)
    {
        if (!minion.ShieldPool.Full) return 1;
        const uint stat = Stat.SupportEnergyShieldLeechDamagePlusPctOnFullEnergyShieldFinal;
        int more = minion.Monster.Effects[stat] + GolemStat(ability.Stats, stat);
        return Math.Max(0, 1 + more / 100d);
    }

    static void GrantMinionShieldLeech(GolemState.Golem minion, SpawnedMonster target, DamagePacket coefficients,
        DamagePacket mitigated, int damage, double now, bool attack)
    {
        if (ReferenceEquals(coefficients, DamagePacket.Empty) || minion.MaximumShield == 0
            || minion.ShieldPool.Full && !(attack && KeepsMinionAttackShieldLeech(minion))
            || target.Effects[Stat.CannotHaveEnergyShieldLeechedFrom] != 0 || target.Effects[Stat.MapMonstersCannotBeLeechedFrom] != 0) return;
        double amount = MinionLeechAmount(coefficients, mitigated, damage);
        if (amount <= 0) return;
        var leech = MinionShieldLeeches.GetOrCreateValue(minion);
        uint maximum = minion.MaximumShield;
        double maximumPerSecond = maximum * (LeechLimits.BaseEnergyShieldRatePercentPerMinute / 6000d);
        if (minion.Monster.Effects[Stat.KeystoneGhostReaver] != 0) maximumPerSecond *= 2;
        leech.Configure(now, new(1, maximumPerSecond, 1));
        int instancePercent = LeechLimits.BaseInstancePercent;
        if (minion.Monster.Effects[Stat.MaximumEnergyShieldLeechAmountPerLeechIsDoubled] != 0) instancePercent *= 2;
        leech.Grant(now, amount, maximum, maximum * (instancePercent / 100d), attack: attack);
    }

    static void RecoverMinionShieldLeech(GolemState.Golem minion, double now)
    {
        if (!MinionShieldLeeches.TryGetValue(minion, out var leech)) return;
        var shield = minion.ShieldPool;
        var effects = minion.Monster.Effects;
        double recovery = leech.TakeRecovery(now);
        if (!shield.Full && effects[Stat.CannotRecoverEnergyShield] == 0 && effects[Stat.NoEnergyShieldRecovery] == 0)
            shield.Gain(recovery * Math.Max(0, 1 + effects[Stat.EnergyShieldRecoveryRatePlusPct] / 100d));
        if (shield.Full) TrimFullMinionShieldLeech(minion, leech, now);
        if (shield.Maximum == 0 || leech.Count == 0) MinionShieldLeeches.Remove(minion);
    }

    static bool KeepsMinionAttackShieldLeech(GolemState.Golem minion) =>
        minion.Monster.Effects[Stat.EnergyShieldLeechFromAttacksDoesNotStopOnFullEnergyShield] != 0;

    static void TrimFullMinionShieldLeech(GolemState.Golem minion, LeechRecoveryState leech, double now)
    {
        if (KeepsMinionAttackShieldLeech(minion)) leech.ClearNonAttack(now);
        else leech.Clear(now);
    }

    static double MinionLifeLeechCap(Player player, GolemState.Golem minion, double now)
    {
        foreach (var link in player.Links.All)
            if (link.Target == minion.Id && ReferenceEquals(VampiricMinionAt(player, link, now), minion.Monster))
                return LeechOf(player).Life.MaximumPerSecond;
        return minion.Monster.MaxLife * LeechLimits.BaseLifeManaRatePercentPerMinute / 6000d;
    }

    static double MinionLeechSpeed(SpawnedMonster monster) =>
        Math.Max(0, 1 + monster.Effects[Stat.LifeLeechSpeedPlusPct] / 100d);

    static void ClearMinionLifeLeechOnFullLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (!MinionLifeLeeches.TryGetValue(fighter, out var leech)) return;
        bool removedActive = leech.Timed.Active(now);
        MinionLifeLeeches.Remove(fighter);
        if (!removedActive || fighter.Monster.Dead || fighter.Monster.Life == 0 || !GolemCurrent(player, fighter)) return;
        var effects = fighter.Monster.Effects;
        var random = AreaRng(player);
        if (effects[Stat.HasAdrenaline] == 0 && !FreshMeatActive(fighter, now)
            && RandomRolls.Chance(effects[Stat.ChanceToGainAdrenalineFor2SecondsOnLeechRemovedByFillingUnreservedLifePct], 100, random))
            AddMinionStatBuff(player, fighter, fighter, WardBreakEffects.AdrenalineDefinition, fighter.Id,
                WardBreakEffects.AdrenalineStats, 2);
        if (RandomRolls.Chance(effects[Stat.ChanceToGainOnslaughtFor4SecondsOnLeechRemovedByFillingUnreservedLifePct], 100, random))
            GainMinionOnslaughtLocked(player, fighter, now, 4);
    }

    static int TakeMinionLifeLeech(Player player, GolemState.Golem minion, double now, double recoveryRate)
    {
        if (!MinionLifeLeeches.TryGetValue(minion, out var leech)) return 0;
        if (minion.Monster.Life >= minion.Monster.MaxLife)
        {
            MinionLifeLeeches.Remove(minion);
            return 0;
        }
        double cap = MinionLifeLeechCap(player, minion, now);
        leech.Timed.Configure(now, new(MinionLeechSpeed(minion.Monster), cap, 1));
        double total = leech.Carry + leech.Timed.TakeRecovery(now) * recoveryRate;
        int heal = (int)Math.Min(int.MaxValue, total);
        leech.Carry = total - heal;
        return heal;
    }
}

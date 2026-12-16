using GameServer.Core.World;

public static partial class Game
{
    // Reuse the ordinary pool caps. The pet's ES pool can change independently of its Life or stat graph.
    sealed record MonsterLeechRules(MonsterModEffects Effects, uint MaxLife, uint MaxShield,
        LeechLimits.Resource Life, LeechLimits.Resource Shield, double LifeSpeed, double ShieldSpeed);

    static readonly RuleTable<SpawnedMonster, MonsterLeechRules> MonsterLeechCache = new();

    static MonsterLeechRules MonsterLeechFor(SpawnedMonster monster, uint? maxShield = null)
    {
        var effects = monster.Effects;
        if (MonsterLeechCache.TryGetValue(monster, out var found) && ReferenceEquals(effects, found.Effects)
            && monster.MaxLife == found.MaxLife && (maxShield is null || maxShield == found.MaxShield))
            return found;

        uint shield = maxShield ?? found?.MaxShield ?? 0;
        int Get(uint key) => key is Stat.MapPlayersCannotLeech or Stat.MapPlayerMaximumLeechRatePlusPct ? 0 : effects[key];
        var limits = LeechLimits.Resolve(Get, monster.MaxLife, 0, shield).Resources;
        double Speed(uint key) => Math.Max(0, 1 + ((double)effects[key] + effects[Stat.LifeManaEsLeechSpeedPlusPct]) / 100);
        double lifeSpeed = Speed(Stat.LifeLeechSpeedPlusPct);
        if (effects[Stat.LifeLeechSpeedIsDoubled] != 0 || effects[Stat.TotalRecoveryPerMinuteFromLifeLeechIsDoubled] != 0)
            lifeSpeed *= 2;
        var rules = new MonsterLeechRules(effects, monster.MaxLife, shield, limits[0], limits[2],
            lifeSpeed, Speed(Stat.EnergyShieldLeechSpeedPlusPct));
        MonsterLeechCache.AddOrUpdate(monster, rules);
        return rules;
    }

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
            uint ceiling = MonsterRecoveryCeiling(monster, monster.Life, monster.MaxLife);
            uint life = RecoveryPool.Advance(monster.Life, ceiling,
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

    // Capture target states and remaining life before the hit can kill or inflict an ailment.
    static (double Life, double Shield) MinionHitLeech(LeechSources? sources, SpawnedMonster target, double now,
        DamagePacket taken, int damage, bool critical, int mark)
    {
        if (damage <= 0 || taken.MinTotal <= 0) return default;
        if (sources is null) return (damage * (mark / 10000d), 0);
        var bonus = sources.TargetBonuses(target, now);
        long life = bonus.Life + mark;
        if (critical) life += (long)sources.LifeLeechOnAttackCritical + sources.LifeLeechOnCritical;
        if (life == 0 && bonus.EnergyShield == 0 && sources.ShieldLeechOnFireHit == 0
            && sources.ElementalLifeLeechVsAilments == 0 && sources.OverkillLifePct == 0
            && ReferenceEquals(sources.Life, DamagePacket.Empty) && ReferenceEquals(sources.EnergyShield, DamagePacket.Empty))
            return default;
        var amounts = sources.TargetAmounts(target, now, taken, damage, life, 0, bonus.EnergyShield);
        double recovered = critical && sources.NoLifeLeechOnCritical ? 0 : amounts.Life + sources.OverkillLife(damage, target.Life);
        return (recovered, amounts.EnergyShield);
    }

    static void GrantMinionHitLeech(Player player, GolemState.Golem minion, SpawnedMonster target, double now,
        (double Life, double Shield) amount, LeechSources? sources, bool attack, bool melee, bool critical)
    {
        var effects = minion.Monster.Effects;
        bool claw = minion.Weapon is { } hand && WeaponIdentity.CountsAs(hand.ItemClass, hand.LocalSources, "Claw");
        double common = effects[Stat.LeechIsInstant] != 0 ? 100 : (double)effects[Stat.LeechPctIsInstant]
            + (claw ? effects[Stat.LeechPctIsInstantWhileWieldingClaw] : 0);
        double power = (double)(sources?.InstantLeechPerEnemyPower ?? 0) * WarcryPower(target.Rarity);
        // Cap each instance before splitting it. Life-only effects never accelerate native ES leech.
        uint before = minion.Shield;
        if (amount.Life > 0)
        {
            bool convert = effects[Stat.KeystoneGhostReaver] != 0 || effects[Stat.LeechEnergyShieldInsteadOfLife] != 0;
            double fraction = InstantMinionLifeLeech(effects, sources, critical, melee, convert, claw, common, power);
            if (!convert)
                GrantMinionLifeLeech(player, minion, target, amount.Life, now, fraction);
            else if (target.Effects[Stat.CannotHaveLifeLeechedFrom] == 0
                && !MonsterLeechFor(minion.Monster, minion.MaximumShield).Life.CannotLeech)
            {
                // Converted life and native ES use separate instance caps. Apply life resistance
                // here and the destination pool's resistance once in GrantMinionShieldLeech.
                double converted = amount.Life * LeechFactor(target.Effects[Stat.ResistLifeLeechPct]);
                GrantMinionShieldLeech(minion, target, converted, now, attack, fraction);
            }
        }
        if (amount.Shield > 0)
            GrantMinionShieldLeech(minion, target, amount.Shield, now, attack, common + power);
        if (before != minion.Shield) PublishEnergyShieldLocked(player, minion);
    }

    static double InstantMinionLifeLeech(MonsterModEffects effects, LeechSources? sources,
        bool critical, bool melee, bool convert, bool claw, double common, double power)
    {
        bool instant = sources?.WeaponLifeLeechInstant == true || effects[Stat.BaseLifeLeechIsInstant] != 0
            || effects[Stat.LifeLeechIsInstant] != 0
            || critical && (effects[Stat.BaseLeechIsInstantOnCritical] != 0 || effects[Stat.LifeAndManaLeechIsInstantOnCritical] != 0)
            || !convert && melee && (effects[Stat.KeystoneVaalPact] != 0 || effects[Stat.MeleeDamageLifeLeechIsInstant] != 0);
        return instant ? 100 : common + effects[Stat.LifeLeechPctIsInstant]
            + (claw ? effects[Stat.LifeLeechPctIsInstantPerEquippedClaw] : 0) + power;
    }

    static void GrantMinionLifeLeech(Player player, GolemState.Golem minion, SpawnedMonster target,
        double amount, double now, double instantPct)
    {
        var monster = minion.Monster;
        if (monster.Life >= monster.MaxLife && !KeepsMinionLifeLeech(monster)
            || target.Effects[Stat.CannotHaveLifeLeechedFrom] != 0 || target.Effects[Stat.MapMonstersCannotBeLeechedFrom] != 0) return;
        amount *= LeechFactor(target.Effects[Stat.ResistLifeLeechPct]);
        if (amount <= 0) return;
        var rules = MonsterLeechFor(monster);
        if (rules.Life.CannotLeech) return;
        var leech = MinionLifeLeeches.GetOrCreateValue(minion);
        ConfigureMinionLifeLeech(player, minion, leech.Timed, rules, now);
        double instant = leech.Timed.Grant(now, amount, monster.MaxLife, rules.Life.MaximumPerInstance, instantPct);
        if (instant <= 0 || monster.Dead || monster.Life == 0 || !GolemCurrent(player, minion)
            || monster.Effects[Stat.CannotRecoverLife] != 0 || monster.Effects[Stat.KeystoneStrengthOfBlood] != 0) return;
        uint ceiling = MonsterRecoveryCeiling(monster, monster.Life, monster.MaxLife);
        if (monster.Life >= ceiling) return;
        double recovered = RecoveryPool.SnapWholePoint(leech.Carry + instant);
        long whole = (long)recovered;
        leech.Carry = recovered - whole;
        if (whole <= 0) return;
        monster.Life = (uint)Math.Min(ceiling, (long)monster.Life + whole);
        if (monster.Life == monster.MaxLife) ClearMinionLifeLeechOnFullLocked(player, minion, now);
        player.Minions.OutputQueue.Add(new([], null, minion.Id, monster, PlayerMinions.OutputKind.Life));
    }

    static bool KeepsMinionLifeLeech(SpawnedMonster monster) =>
        monster.Effects[Stat.LifeLeechDoesNotStopAtFullLife] != 0
        || monster.Effects[Stat.VirtualLifeLeechDoesNotStopAtFullLife] != 0;

    static bool MinionShieldLeeching(GolemState.Golem minion, double now)
    {
        if (minion.Monster is null || !MinionShieldLeeches.TryGetValue(minion, out var leech)) return false;
        if (MonsterLeechFor(minion.Monster, minion.MaximumShield).Shield.CannotLeech)
        {
            MinionShieldLeeches.Remove(minion);
            return false;
        }
        if (minion.ShieldPool.Full) TrimFullMinionShieldLeech(minion, leech, now);
        return leech.Active(now);
    }

    static double MinionShieldLeechDamageFactor(GolemState.Golem minion, GolemState.Ability ability, double now)
    {
        double More(uint key) => Math.Max(0, 1 + ((double)minion.Monster.Effects[key] + GolemStat(ability.Stats, key)) / 100);
        double full = minion.ShieldPool.Full ? More(Stat.SupportEnergyShieldLeechDamagePlusPctOnFullEnergyShieldFinal) : 1;
        double active = More(Stat.SupportEnergyShieldLeechDamagePlusPctWhileLeechingEnergyShieldFinal);
        return active != 1 && MinionShieldLeeching(minion, now) ? full * active : full;
    }

    static void GrantMinionShieldLeech(GolemState.Golem minion, SpawnedMonster target, double amount, double now, bool attack, double instantPct)
    {
        if (minion.MaximumShield == 0
            || minion.ShieldPool.Full && !KeepsMinionShieldLeech(minion) && !(attack && KeepsMinionAttackShieldLeech(minion))
            || target.Effects[Stat.CannotHaveEnergyShieldLeechedFrom] != 0 || target.Effects[Stat.MapMonstersCannotBeLeechedFrom] != 0) return;
        amount *= LeechFactor(target.Effects[Stat.ResistEnergyShieldLeechPct]);
        if (amount <= 0) return;
        var rules = MonsterLeechFor(minion.Monster, minion.MaximumShield);
        if (rules.Shield.CannotLeech) return;
        var leech = MinionShieldLeeches.GetOrCreateValue(minion);
        leech.Configure(now, new(rules.ShieldSpeed, rules.Shield.MaximumPerSecond, 1));
        double instant = leech.Grant(now, amount, minion.MaximumShield, rules.Shield.MaximumPerInstance, instantPct, attack);
        var body = minion.Monster;
        if (instant <= 0 || body.Dead || body.Life == 0 || ShieldRecoupBlocked(key => body.Effects[key])) return;
        minion.ShieldPool.Gain(instant, MonsterRecoveryCeiling(body, minion.Shield, minion.MaximumShield));
        if (minion.ShieldPool.Full) TrimFullMinionShieldLeech(minion, leech, now);
    }

    static void RecoverMinionShieldLeech(GolemState.Golem minion, double now)
    {
        if (!MinionShieldLeeches.TryGetValue(minion, out var leech)) return;
        var shield = minion.ShieldPool;
        var effects = minion.Monster.Effects;
        var rules = MonsterLeechFor(minion.Monster, shield.Maximum);
        if (rules.Shield.CannotLeech) { MinionShieldLeeches.Remove(minion); return; }
        leech.Configure(now, new(rules.ShieldSpeed, rules.Shield.MaximumPerSecond, 1));
        double recovery = leech.TakeRecovery(now);
        if (!shield.Full && effects[Stat.CannotRecoverEnergyShield] == 0 && effects[Stat.NoEnergyShieldRecovery] == 0)
            shield.Gain(recovery * Math.Max(0, 1 + effects[Stat.EnergyShieldRecoveryRatePlusPct] / 100d),
                MonsterRecoveryCeiling(minion.Monster, shield.Current, shield.Maximum));
        if (shield.Full) TrimFullMinionShieldLeech(minion, leech, now);
        if (shield.Maximum == 0 || leech.Count == 0) MinionShieldLeeches.Remove(minion);
    }

    static bool KeepsMinionShieldLeech(GolemState.Golem minion) =>
        minion.Monster.Effects[Stat.EnergyShieldLeechDoesNotStopOnFullEnergyShield] != 0;

    static bool KeepsMinionAttackShieldLeech(GolemState.Golem minion) =>
        minion.Monster.Effects[Stat.EnergyShieldLeechFromAttacksDoesNotStopOnFullEnergyShield] != 0;

    static void TrimFullMinionShieldLeech(GolemState.Golem minion, LeechRecoveryState leech, double now)
    {
        if (KeepsMinionShieldLeech(minion))
        {
            leech.TakeRecovery(now);
            return;
        }
        if (KeepsMinionAttackShieldLeech(minion)) leech.ClearNonAttack(now);
        else leech.Clear(now);
    }

    static void ConfigureMinionLifeLeech(Player player, GolemState.Golem minion, LeechRecoveryState state,
        MonsterLeechRules rules, double now)
    {
        double cap = rules.Life.MaximumPerSecond;
        foreach (var link in player.Links.All)
            if (link.Target == minion.Id && ReferenceEquals(VampiricMinionAt(player, link, now), minion.Monster))
            {
                cap = LeechOf(player).Life.MaximumPerSecond;
                break;
            }
        state.Configure(now, new(rules.LifeSpeed, cap, rules.Effects[Stat.KeystoneStrengthOfBlood] == 0 ? 1 : 0));
    }

    static void ClearMinionLifeLeechOnFullLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (!MinionLifeLeeches.TryGetValue(fighter, out var leech)) return;
        if (KeepsMinionLifeLeech(fighter.Monster))
        {
            leech.Timed.TakeRecovery(now);
            leech.Carry = 0;
            return;
        }
        bool removedActive = leech.Timed.Active(now);
        MinionLifeLeeches.Remove(fighter);
        if (!removedActive || fighter.Monster.Dead || fighter.Monster.Life == 0 || !GolemCurrent(player, fighter)) return;
        var effects = fighter.Monster.Effects;
        if (effects[Stat.DamageRecoupedAsLifePctIfLeechRemovedByFillingRecently] != 0)
            MinionRegeneration.GetOrCreateValue(fighter).LeechFilledAt = now;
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
        var rules = MonsterLeechFor(minion.Monster);
        if (minion.Monster.Life >= minion.Monster.MaxLife)
        {
            leech.Timed.TakeRecovery(now);
            leech.Carry = 0;
            if (rules.Life.CannotLeech || !KeepsMinionLifeLeech(minion.Monster) || leech.Timed.Count == 0)
                MinionLifeLeeches.Remove(minion);
            else ConfigureMinionLifeLeech(player, minion, leech.Timed, rules, now);
            return 0;
        }
        if (rules.Life.CannotLeech) { MinionLifeLeeches.Remove(minion); return 0; }
        ConfigureMinionLifeLeech(player, minion, leech.Timed, rules, now);
        double total = RecoveryPool.SnapWholePoint(leech.Carry + leech.Timed.TakeRecovery(now) * recoveryRate);
        int heal = (int)Math.Min(int.MaxValue, total);
        leech.Carry = total - heal;
        return heal;
    }
}

using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed record CompanionDefence(CompanionHitRecovery Recovery, EnergyShield Shield, Func<(bool Staff, bool Shield)> Equipment);
    static readonly RuleTable<ActiveCompanion, CompanionDefence> CompanionDefences = new();

    // Charge grants (including shared charges) reach the body without the active handle.
    static readonly RuleTable<SpawnedMonster, RecentEvents> CompanionEvents = new();
    static readonly RuleTable<SpawnedMonster, CompanionDefence> CompanionDefencesByMonster = new();

    internal static void CompanionPoolsChanged(SpawnedMonster body, double now)
    {
        if (CompanionDefencesByMonster.TryGetValue(body, out var entry))
            entry.Recovery.PoolsChanged(body, entry.Shield, now);
    }

    // Owned by one hired mercenary. Its attacks share limits and timed recovery with its spells.
    public sealed class CompanionHitRecovery
    {
        readonly LeechSession leech = new();
        public (bool Life, bool Mana, bool EnergyShield) ActiveLeech(double now) => leech.Active(now);
        public RecentEvents Recent { get; } = new();
        MonsterModEffects? configured;
        uint maxLife, maxShield;
        int claws;
        bool low;
        double? vampiricCap;

        TimedLifeRecovery? blockRegen;
        readonly RecoupRecovery lifeRecoup = new(), shieldRecoup = new();

        public void Recoup(SpawnedMonster body, EnergyShield shield, DamagePacket taken, double now,
            bool suppressed, bool critical, bool enemy)
        {
            int Get(uint key) => body.Effects[key];
            long extra = critical ? Get(Stat.DamageTakenFromCriticalsRecoupedAsLifePct) : 0;
            if (Get(Stat.DamageTakenWhileFrozenRecoupedAsLifePct) != 0
                && body.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0)
                extra += Get(Stat.DamageTakenWhileFrozenRecoupedAsLifePct);
            if (now - leech.LifeRemovedByFillingAt is >= 0 and <= RecentEvents.WindowSeconds)
                extra += Get(Stat.DamageRecoupedAsLifePctIfLeechRemovedByFillingRecently);
            double life = UnscaledLifeRecoup(Get, taken, extra);
            bool convert = Get(Stat.LifeRecoupAppliesToEnergyShieldInstead) != 0;
            if (!convert && life > 0 && !LifeRecovery.NonLeechBlocked(Get))
                lifeRecoup.Add(now, life * RecoupRate(Get, shield: false), LifeRecoupSeconds(Get));
            if (shield.Maximum == 0 || ShieldRecoupBlocked(Get)) return;
            double rate = RecoupRate(Get, shield: true);
            double native = UnscaledShieldRecoup(Get, taken, suppressed);
            if (convert)
                shieldRecoup.Add(now, life * rate, LifeRecoupSeconds(Get));
            else if (Get(Stat.LifeRecoupAlsoAppliesToEnergyShield) != 0)
            {
                double shared = taken.MinTotal * (long)Get(Stat.DamageTakenGoesToLifeManaEsOver4SecondsPct) / 100d;
                native += Math.Max(0, life - shared);
            }
            shieldRecoup.Add(now, native * rate, ShieldRecoupSeconds(Get));
            if (enemy && taken[DamageType.Physical].Min > 0)
                shieldRecoup.Add(now, shield.Maximum * (Get(Stat.RecoverPctEnergyShieldOver1SecondWhenYouTakePhysicalDamageFromEnemyHits)
                    / 100d) * rate, 1);
        }

        public double TakeRecoup(SpawnedMonster body, EnergyShield shield, double now)
        {
            int Get(uint key) => body.Effects[key];
            double es = shieldRecoup.Take(now);
            if (es > 0 && !ShieldRecoupBlocked(Get))
                shield.Gain(es, MonsterRecoveryCeiling(body, shield.Current, shield.Maximum));
            return lifeRecoup.Take(now);
        }

        public void Bind(ActiveCompanion companion, EnergyShield shield, Func<(bool Staff, bool Shield)> equipment)
        {
            var defence = new CompanionDefence(this, shield, equipment);
            CompanionDefences.AddOrUpdate(companion, defence);
            CompanionEvents.AddOrUpdate(companion.Monster, Recent);
            CompanionDefencesByMonster.AddOrUpdate(companion.Monster, defence);
        }

        internal void StartBlockRegen(double now, double amount, Func<uint, int> get) =>
            BeginOneSecondRegeneration(blockRegen ??= new(), now, amount, get);

        public double TakeBlockRegen(double now) => blockRegen?.Take(now) ?? 0;

        public void Killed(Player player, uint id, SpawnedMonster body, EnergyShield shield, int level,
            SpawnedMonster target, MonsterModEffects effects, IReadOnlyDictionary<uint, int>? skill, Random random, double now)
        {
            if (body.Dead || body.Life == 0) return;
            Recent.Record(StatConditions.KilledEnemy, now);
            if (target.CursedAtDeath) Recent.Record(StatConditions.KilledCursedEnemy, now);
            int Get(uint key) => ActorScale.Saturate((long)effects[key] + (skill?.GetValueOrDefault(key) ?? 0));
            var recovery = KillRecovery.From(Get, level, ItemEffectRules.Enabled ? ItemEffectRules.For(player) : null);
            var k = ResolveKillRecovery(recovery, target, now, !LifeRecovery.NonLeechBlocked(Get), null, random, out int stacks);
            uint life = body.Life, es = shield.Current;
            double change = KillLifeChange(k, body.MaxLife, recovery.When.LifePermyriadPerPoison, stacks);
            body.Life = (uint)Math.Clamp(life + change, 0, MonsterRecoveryCeiling(body, life, body.MaxLife));
            if (k.LifeLossPct > 0)
                body.Life = (uint)Math.Max(0, body.Life - body.MaxLife * (long)k.LifeLossPct / 100);
            if (k.EnergyShieldLossPct > 0)
            {
                double carry = 0;
                shield.Lose(shield.Maximum * (long)k.EnergyShieldLossPct / 100, ref carry);
            }
            if (body.Life > 0)
            {
                double gain = Math.Floor(k.EnergyShield + shield.Maximum * (double)k.EnergyShieldPct / 100);
                if (gain > 0) shield.Gain(gain, MonsterRecoveryCeiling(body, shield.Current, shield.Maximum));
            }
            PoolsChanged(body, shield, now);
            if (body.Life != life) player.Area.Life.Set(id, AreaLife.LifePool, body.Life);
            if (shield.Current != es) player.Area.Life.Set(id, AreaLife.EnergyShieldPool, shield.Current);
        }

        public void Clear(double now)
        {
            leech.Clear(now);
            blockRegen?.Clear();
            lifeRecoup.Clear();
            shieldRecoup.Clear();
            configured = null;
            vampiricCap = null;
            Recent.Clear();
        }

        void Configure(Player? player, SpawnedMonster body, EnergyShield shield, MonsterModEffects effects, int equippedClaws, double now)
        {
            double? vampiricLifeMaxPerSecond = null;
            if (player is not null && player.Links.Count > 0)
                foreach (var link in player.Links.All)
                    if (ReferenceEquals(VampiricMinionAt(player, link, now), body))
                    {
                        vampiricLifeMaxPerSecond = LeechOf(player).Life.MaximumPerSecond;
                        break;
                    }
            bool onLowLife = effects[Stat.CannotLeechWhenOnLowLife] != 0 && MonsterOnLowLife(body);
            if (ReferenceEquals(configured, effects) && maxLife == body.MaxLife && maxShield == shield.Maximum
                && low == onLowLife && claws == equippedClaws && vampiricCap == vampiricLifeMaxPerSecond) return;
            configured = effects;
            low = onLowLife;
            maxLife = body.MaxLife;
            maxShield = shield.Maximum;
            claws = equippedClaws;
            vampiricCap = vampiricLifeMaxPerSecond;
            int Get(uint key) => key is Stat.MapPlayersCannotLeech or Stat.MapPlayerMaximumLeechRatePlusPct
                or Stat.MapPlayerLifeAndEsRecoverySpeedPlusPctFinal or Stat.EnergyShieldRecoverySpeedPlusPctFinalFromMap
                or Stat.LifeRecoverySpeedPlusPctFinalFromMap ? 0 : effects[key];
            var limits = LeechLimits.Resolve(Get, maxLife, 0, maxShield, onLowLife: low);
            leech.Configure(now, limits, Get, replacements: null, equippedClaws: claws,
                lifeMaximumPerSecondOverride: vampiricLifeMaxPerSecond);
        }

        public void PoolsChanged(SpawnedMonster body, EnergyShield shield, double now)
        {
            if (configured is not null)
                leech.ClearFull(now, body.Life >= body.MaxLife, true, shield.Full);
        }

        public double Take(SpawnedMonster body, EnergyShield shield, double now) =>
            Take(null, body, shield, now);

        public double Take(Player? player, SpawnedMonster body, EnergyShield shield, double now)
        {
            if (configured is null) return 0;
            Configure(player, body, shield, body.Effects, claws, now);
            var recovery = leech.TakeRecovery(now);
            if (recovery.EnergyShield > 0)
            {
                double amount = recovery.EnergyShield;
                double whole = Math.Round(amount);
                if (Math.Abs(whole - amount) < 1e-9) amount = whole;
                shield.Gain(amount, MonsterRecoveryCeiling(body, shield.Current, shield.Maximum));
            }
            PoolsChanged(body, shield, now);
            return recovery.Life;
        }

        public void Hit(Player player, uint id, SpawnedMonster body, EnergyShield shield, int equippedClaws,
            uint targetId, SpawnedMonster target, uint previousLife, MonsterAttack attack, bool projectile,
            MonsterModEffects effects, IReadOnlyDictionary<uint, int>? skill, IReadOnlyDictionary<uint, int>? local,
            DamagePacket taken, int damage, bool critical, Random random, double now)
        {
            if (body.Dead || body.Life == 0 || damage <= 0) return;
            bool isAttack = !attack.Spell && !attack.Secondary;
            Recent.RecordHit(now, critical, isAttack);
            if (target.Rarity == MonsterRarity.Unique) Recent.Record(StatConditions.HitUniqueEnemy, now);
            int Get(uint key) => key switch
            {
                Stat.IsIgnited => body.Ignites.IgnitedAt(now) ? 1 : 0,
                Stat.CurrentEnduranceCharges => MonsterEffectiveCharges(body, ChargeType.Endurance),
                Stat.CurrentFrenzyCharges => MonsterEffectiveCharges(body, ChargeType.Frenzy),
                Stat.CurrentPowerCharges => MonsterEffectiveCharges(body, ChargeType.Power),
                _ => ActorScale.Saturate((long)effects[key] + (skill?.GetValueOrDefault(key) ?? 0)),
            };
            var sources = LeechSources.From(Get, isAttack, local is null ? null : local.GetValueOrDefault, attack.Secondary);
            var (life, _, es) = sources.TargetBonuses(target, now);
            long gain = sources.GainOnHit.Life;
            if (isAttack && target.HasCurses)
            {
                var curses = target.Curses.StatsAt(now);
                life += Math.Max(0, curses.GetValueOrDefault(Stat.LifeLeechOnAnyDamageWhenHitByAttackPermyriad));
                gain += curses.GetValueOrDefault(Stat.LifeGrantedWhenHitByAttacks);
                if (target.Curses.HasActive(now)) gain += sources.GainOnCursedAttackHit.Life;
            }
            if (critical) life += (long)sources.LifeLeechOnCritical + sources.LifeLeechOnAttackCritical;
            if (Recent.Happened(StatConditions.KilledEnemy, now)) life += sources.LifeAndManaLeechAfterKill;
            var amounts = sources.TargetAmounts(target, now, taken, damage, life, 0, es);
            amounts.Life += sources.OverkillLife(damage, previousLife);
            if (critical && sources.NoLifeLeechOnCritical) amounts.Life = 0;
            amounts.Mana = 0; // The companion has no spendable Mana pool.
            if (sources.LifeOnBleedingHit > 0 && target.Bleeds.IgnitedAt(now)) gain += sources.LifeOnBleedingHit;
            if (sources.LifeOnIgnitedHit > 0 && target.Ignites.IgnitedAt(now)) gain += sources.LifeOnIgnitedHit;
            if (sources.LifeOnBlindedHit > 0 && Blinded(player, targetId, now)) gain += sources.LifeOnBlindedHit;
            if (sources.LifeOnElementalAilmentHit > 0)
                gain += JewelRound5LifeGainOnHitFromAilments(sources.LifeOnElementalAilmentHit, target, now);
            if (sources.LifeOnLeechingHit > 0 && leech.Active(now) is var active && (active.Life || active.EnergyShield))
                gain += sources.LifeOnLeechingHit;
            if (sources.ChanceToGain200LifeOnAttackHit > 0 && !LifeRecovery.NonLeechBlocked(Get)
                && RandomRolls.Chance(sources.ChanceToGain200LifeOnAttackHit, 100, random)) gain += 200;
            if (amounts.Life <= 0 && amounts.EnergyShield <= 0 && gain <= 0 && sources.GainOnHit.EnergyShield <= 0) return;

            Configure(player, body, shield, effects, equippedClaws, now);
            var victim = target.Effects;
            if (victim[Stat.MapMonstersCannotBeLeechedFrom] != 0) amounts = default;
            else
            {
                ScaleTargetLeech(victim, leech.ConvertsLifeToEnergyShield, ref amounts.Life, ref amounts.EnergyShield);
                if (victim[Stat.CannotHaveLifeLeechedFrom] != 0) amounts.Life = 0;
                if (victim[Stat.CannotHaveEnergyShieldLeechedFrom] != 0)
                {
                    amounts.EnergyShield = 0;
                    if (leech.ConvertsLifeToEnergyShield) amounts.Life = 0;
                }
            }

            var instant = leech.HitWithWeapon(now, amounts, body.Life >= body.MaxLife, true, shield.Full,
                isAttack, isAttack && !projectile && !attack.Ranged, sources.WeaponLifeLeechInstant,
                (double)sources.InstantLeechPerEnemyPower * WarcryPower(target.Rarity), critical: critical);
            uint before = body.Life, beforeShield = shield.Current;
            if (leech.RecoversLife)
            {
                double recovered = instant.Life + (LifeRecovery.NonLeechBlocked(Get) ? 0 : Math.Max(0, gain));
                body.Life = RecoveryPool.Advance(before, MonsterRecoveryCeiling(body, before, body.MaxLife),
                    recovered, ref leech.LifeInstantCarry, minimum: 1);
            }
            if (leech.RecoversEnergyShield)
                shield.Gain(instant.EnergyShield + sources.GainOnHit.EnergyShield, MonsterRecoveryCeiling(body, beforeShield, shield.Maximum));
            PoolsChanged(body, shield, now);
            if (body.Life != before) player.Area.Life.Set(id, AreaLife.LifePool, body.Life);
            if (shield.Current != beforeShield) player.Area.Life.Set(id, AreaLife.EnergyShieldPool, shield.Current);
        }
    }
}

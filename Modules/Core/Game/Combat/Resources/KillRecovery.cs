/// <summary>
/// Life, Mana and Energy Shield the player recovers when they kill an enemy: the flat "X Life gained on Kill" (base plus
/// per character level) and "Recover X% of Life on Kill" of the maximum pool. PoB (CalcOffence "LifeOnKill") floors the
/// sum and applies no recovery rate. The cannot-recover Life/ES flags stop their pool's share. <see cref="When"/> holds the
/// amounts that need the killed enemy's ailments, which <see cref="For"/> adds.
/// </summary>
public readonly record struct KillRecovery(int Life, int LifePct, int Mana, int ManaPct, int EnergyShield, int EnergyShieldPct)
{
    // "Gain X Life per Ignited Enemy Killed", "Recover X% of Life on Killing a Chilled Enemy", "+X Energy Shield gained on
    // Killing a Shocked Enemy", "+X Mana gained on Killing a Frozen Enemy".
    public readonly record struct Ailing(int IgnitedLife, int ChilledLifePct, int ShockedEnergyShield, int FrozenMana)
    {
        public int PoisonedLifePct { get; init; }
        public int LifePermyriadPerPoison { get; init; }
        public int CursedLifePct { get; init; }
        public int CursedEnergyShieldPct { get; init; }
        public int LifePctPerWither { get; init; }
    }
    public Ailing When { get; init; }
    public int LifeLossPct { get; init; }
    public int EnergyShieldLossPct { get; init; }

    static readonly string[] LifeFlatInputs = ["base", "per_level", "level", "allowed"],
        PoolPctInputs = ["percent", "allowed"],
        ManaFlatInputs = ["base", "per_level", "level"],
        ManaPctInputs = ["recover_pct", "max_mana_pct"],
        EsFlatInputs = ["base", "per_level", "level", "allowed"];
    static (int Version, Formula? LifeFlat, Formula? LifePct, Formula? ManaFlat, Formula? ManaPct, Formula? EsFlat, Formula? EsPct) _formulas =
        (-1, null, null, null, null, null, null);

    static (int Version, Formula? LifeFlat, Formula? LifePct, Formula? ManaFlat, Formula? ManaPct, Formula? EsFlat, Formula? EsPct) Formulas()
    {
        var cached = _formulas;
        int version = Quantities.Version;
        if (cached.Version == version) return cached;
        cached = (version,
            Quantities.For("life_gained_on_kill", LifeFlatInputs),
            Quantities.For("life_%_recovered_on_kill", PoolPctInputs),
            Quantities.For("mana_gained_on_kill", ManaFlatInputs),
            Quantities.For("mana_%_recovered_on_kill", ManaPctInputs),
            Quantities.For("energy_shield_gained_on_kill", EsFlatInputs),
            Quantities.For("energy_shield_%_recovered_on_kill", PoolPctInputs));
        _formulas = cached;
        return cached;
    }

    public static int ComputeLifeGained(int baseGain, int perLevel, int level, bool allowed)
    {
        int raw = ActorScale.Saturate(baseGain + (long)perLevel * level);
        int code = allowed ? raw : Math.Min(0, raw);
        return Formulas().LifeFlat is { } f ? (int)Math.Clamp(Quantities.Run(f, code, [baseGain, perLevel, level, allowed ? 1 : 0]), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeLifePct(int percent, bool allowed)
    {
        int code = allowed ? percent : 0;
        return Formulas().LifePct is { } f ? (int)Math.Clamp(Quantities.Run(f, code, [percent, allowed ? 1 : 0]), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeManaGained(int baseGain, int perLevel, int level)
    {
        int code = ActorScale.Saturate(baseGain + (long)perLevel * level);
        return Formulas().ManaFlat is { } f ? (int)Math.Clamp(Quantities.Run(f, code, [baseGain, perLevel, level]), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeManaPct(int recoverPct, int maxManaPct)
    {
        int code = ActorScale.Saturate((long)recoverPct + maxManaPct);
        return Formulas().ManaPct is { } f ? (int)Math.Clamp(Quantities.Run(f, code, [recoverPct, maxManaPct]), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEnergyShieldGained(int baseGain, int perLevel, int level, bool allowed)
    {
        int code = allowed ? ActorScale.Saturate(baseGain + (long)perLevel * level) : 0;
        return Formulas().EsFlat is { } f ? (int)Math.Clamp(Quantities.Run(f, code, [baseGain, perLevel, level, allowed ? 1 : 0]), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEnergyShieldPct(int percent, bool allowed)
    {
        int code = allowed ? percent : 0;
        return Formulas().EsPct is { } f ? (int)Math.Clamp(Quantities.Run(f, code, [percent, allowed ? 1 : 0]), int.MinValue, int.MaxValue) : code;
    }

    public static KillRecovery From(Func<uint, int> get, int level) => From(get, level, null);

    internal static KillRecovery From(Func<uint, int> get, int level, ItemEffectRules? rules)
    {
        bool life = !LifeRecovery.NonLeechBlocked(get), shield = get(Stat.CannotRecoverEnergyShield) == 0;
        int lifeGain, lifePct, mana, manaPct, es, esPct;
        if (rules != null)
        {
            var r = rules.RecoveryOnKill(get, level, life, shield);
            lifeGain = life ? r.Life : Math.Min(0, r.Life);
            lifePct = r.LifePct;
            mana = r.Mana;
            manaPct = r.ManaPct;
            es = r.EnergyShield;
            esPct = r.EnergyShieldPct;
        }
        else
        {
            lifeGain = ComputeLifeGained(get(Stat.BaseLifeGainedOnEnemyDeath), get(Stat.LifeGainedOnEnemyDeathPerLevel), level, life);
            lifePct = ComputeLifePct(get(Stat.RecoverPctMaximumLifeOnKill), life);
            mana = ComputeManaGained(get(Stat.BaseManaGainedOnEnemyDeath), get(Stat.ManaGainedOnEnemyDeathPerLevel), level);
            manaPct = ComputeManaPct(get(Stat.RecoverPctMaximumManaOnKill), get(Stat.MaximumManaPctGainedOnKill));
            es = ComputeEnergyShieldGained(get(Stat.BaseEnergyShieldGainedOnEnemyDeath), get(Stat.EnergyShieldGainedOnEnemyDeathPerLevel), level, shield);
            esPct = ComputeEnergyShieldPct(get(Stat.RecoverEnergyShieldPctOnKill), shield);
        }
        var elemental = rules != null ? rules.ElementalRecoveryOnKill(get, life, shield) : new Ailing(
            life ? get(Stat.LifeGainedOnKillingIgnitedEnemies) : 0, life ? get(Stat.RecoverPctMaximumLifeOnKillingChilledEnemy) : 0,
            shield ? get(Stat.GainXEnergyShieldOnKillingShockedEnemy) : 0, get(Stat.RecoverXManaOnKillingFrozenEnemy));
        return new(lifeGain, lifePct, mana, manaPct, es, esPct)
        {
            When = elemental with
            {
                PoisonedLifePct = life ? get(Stat.RecoverPctMaximumLifeOnKillingPoisonedEnemy) : 0,
                LifePermyriadPerPoison = life ? get(Stat.RecoverPermyriadMaximumLifePerPoisonOnEnemyOnKill) : 0,
                CursedLifePct = life ? get(Stat.RecoverPctMaximumLifeOnKillingCursedEnemy) : 0,
                CursedEnergyShieldPct = shield ? get(Stat.RecoverPctMaximumEnergyShieldOnKillingCursedEnemy) : 0,
                LifePctPerWither = life ? get(Stat.LifeGainedOnKillPerWitherStackOnSlainEnemyPct) : 0,
            },
            LifeLossPct = Math.Max(0, get(Stat.MaximumLifePctLostOnKill)),
            EnergyShieldLossPct = Math.Max(0, get(Stat.MaximumEnergyShieldPctLostOnKill)),
        };
    }

    // What a kill of an enemy in this state recovers.
    public KillRecovery For(bool ignited, bool chilled, bool shocked, bool frozen) => this with
    {
        Life = Life + (ignited ? When.IgnitedLife : 0), LifePct = LifePct + (chilled ? When.ChilledLifePct : 0),
        EnergyShield = EnergyShield + (shocked ? When.ShockedEnergyShield : 0), Mana = Mana + (frozen ? When.FrozenMana : 0),
        When = default,
    };
}

public static partial class Game
{
    // A hostile monster the player killed (MonsterKilled, CommitProjectileKill): its "on kill" recovery, at once. The
    // amounts follow the last player stat snapshot (ConfigureLeech), so a pack's deaths do not each rebuild the stats.
    public static void RecoverOnKill(Player player, SpawnedMonster m)
    {
        if (RecoverOnKill(player, m, null) is int deathEpoch)
            _ = AreaFrames.Start(() => PlayerDiedAtEpoch(player, "death from life lost on kill", deathEpoch));
    }

    static int? RecoverOnKill(Player player, SpawnedMonster m, TinctureKillBonus? tincture)
    {
        var session = LeechOf(player);
        if (player.PlayerLife == 0) return null;
        // The corpse keeps its killing hit's ailments (wiki Ailment: they count as killing an affected enemy); a
        // shattered one kept only that it was frozen.
        double now = ProjectileWorldTime(player);
        var k = session.OnKill.For(m.Ignites.Burning || m.Ignites.DiedBurning, m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
            m.Ailments.ShockedAtDeath(now), m.Ailments.FrozenAtDeath(now));
        var conditions = session.OnKill.When;
        if (m.CursedAtDeath)
            k = k with
            {
                LifePct = ActorScale.Saturate((long)k.LifePct + conditions.CursedLifePct),
                EnergyShieldPct = ActorScale.Saturate((long)k.EnergyShieldPct + conditions.CursedEnergyShieldPct),
            };
        int poisonStacks = conditions.PoisonedLifePct != 0 || conditions.LifePermyriadPerPoison != 0
            ? m.Poisons.StacksAtDeath(now) : 0;
        if (poisonStacks > 0)
            k = k with { LifePct = ActorScale.Saturate((long)k.LifePct + conditions.PoisonedLifePct) };
        if (conditions.LifePctPerWither != 0 && m.WitherStacksAtDeath > 0)
            k = k with { LifePct = ActorScale.Saturate((long)k.LifePct + (long)m.WitherStacksAtDeath * conditions.LifePctPerWither) };
        k = k with { Life = k.Life + (session.RecoversLife ? m.Curses[Stat.LifeGrantedWhenKilled] + (tincture?.Life ?? 0) : 0),
            Mana = k.Mana + m.Curses[Stat.ManaGrantedWhenKilled] + (tincture?.Mana ?? 0) };
        static double Amount(int flat, int pct, uint maximum) => Math.Floor(flat + maximum * (double)pct / 100);
        uint life = player.PlayerLife, mana = player.PlayerMana;
        int medallionPct = session.RecoversLife && !session.LifeGainOnHitBlocked ? BloodsoakedRecoveryPct(player, attackHit: false) : 0;
        double lifeChange = conditions.LifePermyriadPerPoison == 0 || poisonStacks == 0
            ? Amount(k.Life, k.LifePct + medallionPct, player.PlayerMaxLife)
            : (double)decimal.Floor(k.Life + player.PlayerMaxLife
                * ((k.LifePct + (decimal)medallionPct) * 100m + poisonStacks * (decimal)conditions.LifePermyriadPerPoison) / 10_000m);
        player.PlayerLife = lifeChange < 0 ? VaalImmortalCallLife(player, (uint)Math.Max(0, life + lifeChange), now)
            : PetrifiedBlood.RecoverLife(player, life, lifeChange, ref session.LifeInstantCarry, minimum: 1);
        if (k.LifeLossPct > 0)
            player.PlayerLife = VaalImmortalCallLife(player,
                (uint)Math.Max(0, player.PlayerLife - player.PlayerMaxLife * (long)k.LifeLossPct / 100), now);
        if (k.EnergyShieldLossPct > 0)
        {
            double carry = 0;
            player.EnergyShield.Lose(player.EnergyShield.Maximum * (long)k.EnergyShieldLossPct / 100, ref carry);
        }
        // Sent with the next vitals update, as instant leech is.
        session.InstantLifeChanged |= life != player.PlayerLife;
        if (player.PlayerLife == 0)
        {
            player.InvalidateIncomingHits();
            ClearWardBreakOnDeath(player);
            RecordHardcoreDeath(player);
            return player.IncomingHitEpoch;
        }
        if (!ManaRecoveryBlocked(player, ProjectileWorldTime(player)))
            player.PlayerMana = RecoveryPool.Advance(mana, (uint)UnreservedMana(player), Math.Max(0, Amount(k.Mana, k.ManaPct, player.Pools.Mana)),
                ref session.ManaInstantCarry);
        player.EnergyShield.Gain(Math.Max(0, Amount(k.EnergyShield, k.EnergyShieldPct, player.EnergyShield.Maximum)));
        session.InstantManaChanged |= mana != player.PlayerMana;
        return null;
    }

    /// <summary>An ailment taken off the player at once (the effect rules' "remove"), with the helpers a flask's own
    /// removal uses; <paramref name="seconds"/> of protection after it, 0 for none.</summary>
    public static void RemoveByRuleLocked(Player player, string what, double seconds, double now)
    {
        bool all = what == "ailments", elemental = all || what == "elemental";
        if (all || what == "bleeding") player.IncomingAilments.RemoveOrProtectBleeding(now, seconds);
        if (all || what == "poison") player.IncomingAilments.RemoveOrProtectPoison(now, seconds);
        if ((all || what == "corrupted_blood") && CorruptedBloodStacks(player, now) > 0) RemoveCorruptedBlood(player, now, seconds);
        if ((elemental || what == "chill_freeze") && player.ElementalAilments.RemoveOrProtectChillFreeze(now, seconds))
        {
            if (player.FreezeHeldUntil > now) player.FreezeHeldUntil = now;
            player.ApplyMovementSpeedAt(now);
        }
        if (elemental || what == "ignite")
        {
            player.ElementalAilments.RemoveOrProtectIgnite(now, seconds);
            EndFlameTouched(player, now);
        }
        if (elemental || what == "shock") player.ElementalAilments.RemoveOrProtectShock(now, seconds);
    }

    /// <summary>Life, mana or energy shield gained or lost at once (the effect rules' "recover"): <paramref name="flat"/>
    /// plus <paramref name="percent"/> of the pool's maximum. A gain goes through the same recovery as a kill's; a
    /// loss is not damage (nothing mitigates it, and it does not interrupt the recharge) and leaves 1 life.</summary>
    public static void RecoverByRuleLocked(Player player, string pool, bool lose, double flat, double percent)
    {
        if (player.PlayerLife == 0) return;
        var session = LeechOf(player);
        double Amount(uint maximum) => Math.Max(0, Math.Floor(flat + maximum * percent / 100));
        switch (pool)
        {
            case "life":
                uint life = player.PlayerLife;
                if (lose) player.PlayerLife = (uint)Math.Max(1, life - Math.Min(life - 1, Amount(player.PlayerMaxLife)));
                else player.PlayerLife = PetrifiedBlood.RecoverLife(player, life, Amount(player.PlayerMaxLife), ref session.LifeInstantCarry, minimum: 1);
                session.InstantLifeChanged |= life != player.PlayerLife;
                break;
            case "mana":
                uint mana = player.PlayerMana;
                if (lose) player.PlayerMana = (uint)Math.Max(0, mana - Math.Min(mana, Amount(player.Pools.Mana)));
                else player.PlayerMana = RecoveryPool.Advance(mana, (uint)UnreservedMana(player), Amount(player.Pools.Mana), ref session.ManaInstantCarry);
                session.InstantManaChanged |= mana != player.PlayerMana;
                break;
            case "energy_shield":
                double carry = 0;
                if (lose) player.EnergyShield.Lose(Amount(player.EnergyShield.Maximum), ref carry);
                else player.EnergyShield.Gain(Amount(player.EnergyShield.Maximum));
                break;
        }
    }
}

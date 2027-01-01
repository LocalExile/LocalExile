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
    // The Recovery Mastery's "X% chance to Recover all Life when you Kill an Enemy".
    public int FullLifeChance { get; init; }

    static readonly string[] GainedOnKillInputs = ["base", "per_level", "level", "allowed"];
    static readonly string[] PctOnKillInputs = ["percent", "allowed"];
    static readonly string[] ManaGainedInputs = ["base", "per_level", "level"];
    static readonly string[] ManaPctInputs = ["recover_pct", "max_mana_pct"];

    public static KillRecovery From(Func<uint, int> get, int level) => From(get, level, null);

    internal static KillRecovery From(Func<uint, int> get, int level, ItemEffectRules? rules)
    {
        bool life = !LifeRecovery.NonLeechBlocked(get),
            shield = get(Stat.CannotRecoverEnergyShield) == 0 && get(Stat.NoEnergyShieldRecovery) == 0;
        int flatLife, lifePct, mana, manaPct, es, esPct;
        int lifeBase = 0, lifePerLvl = 0, rawLifePct = 0;
        int manaBase = 0, manaPerLvl = 0, recManaPct = 0, maxManaPct = 0;
        int esBase = 0, esPerLvl = 0, rawEsPct = 0;
        if (rules != null)
        {
            (flatLife, lifePct, mana, manaPct, es, esPct) = rules.RecoveryOnKill(get, level, life, shield);
            if (!life) flatLife = Math.Min(0, flatLife);
            if (Quantities.HasOverrides)
            {
                lifeBase = get(Stat.BaseLifeGainedOnEnemyDeath);
                lifePerLvl = get(Stat.LifeGainedOnEnemyDeathPerLevel);
                rawLifePct = get(Stat.RecoverPctMaximumLifeOnKill);
                manaBase = get(Stat.BaseManaGainedOnEnemyDeath);
                manaPerLvl = get(Stat.ManaGainedOnEnemyDeathPerLevel);
                recManaPct = get(Stat.RecoverPctMaximumManaOnKill);
                maxManaPct = get(Stat.MaximumManaPctGainedOnKill);
                esBase = get(Stat.BaseEnergyShieldGainedOnEnemyDeath);
                esPerLvl = get(Stat.EnergyShieldGainedOnEnemyDeathPerLevel);
                rawEsPct = get(Stat.RecoverEnergyShieldPctOnKill);
            }
        }
        else
        {
            lifeBase = get(Stat.BaseLifeGainedOnEnemyDeath);
            lifePerLvl = get(Stat.LifeGainedOnEnemyDeathPerLevel);
            flatLife = ActorScale.Saturate(lifeBase + (long)lifePerLvl * level);
            flatLife = life ? flatLife : Math.Min(0, flatLife);
            rawLifePct = get(Stat.RecoverPctMaximumLifeOnKill);
            lifePct = life ? rawLifePct : 0;
            manaBase = get(Stat.BaseManaGainedOnEnemyDeath);
            manaPerLvl = get(Stat.ManaGainedOnEnemyDeathPerLevel);
            mana = manaBase + manaPerLvl * level;
            recManaPct = get(Stat.RecoverPctMaximumManaOnKill);
            maxManaPct = get(Stat.MaximumManaPctGainedOnKill);
            manaPct = recManaPct + maxManaPct;
            esBase = get(Stat.BaseEnergyShieldGainedOnEnemyDeath);
            esPerLvl = get(Stat.EnergyShieldGainedOnEnemyDeathPerLevel);
            es = shield ? esBase + esPerLvl * level : 0;
            rawEsPct = get(Stat.RecoverEnergyShieldPctOnKill);
            esPct = shield ? rawEsPct : 0;
        }
        if (Quantities.HasOverrides)
        {
            flatLife = (int)Math.Clamp(Quantities.Of("life_gained_on_kill", flatLife, GainedOnKillInputs, [lifeBase, lifePerLvl, level, life ? 1 : 0]), int.MinValue, int.MaxValue);
            lifePct = (int)Math.Clamp(Quantities.Of("life_%_recovered_on_kill", lifePct, PctOnKillInputs, [rawLifePct, life ? 1 : 0]), int.MinValue, int.MaxValue);
            mana = (int)Math.Clamp(Quantities.Of("mana_gained_on_kill", mana, ManaGainedInputs, [manaBase, manaPerLvl, level]), int.MinValue, int.MaxValue);
            manaPct = (int)Math.Clamp(Quantities.Of("mana_%_recovered_on_kill", manaPct, ManaPctInputs, [recManaPct, maxManaPct]), int.MinValue, int.MaxValue);
            es = (int)Math.Clamp(Quantities.Of("energy_shield_gained_on_kill", es, GainedOnKillInputs, [esBase, esPerLvl, level, shield ? 1 : 0]), int.MinValue, int.MaxValue);
            esPct = (int)Math.Clamp(Quantities.Of("energy_shield_%_recovered_on_kill", esPct, PctOnKillInputs, [rawEsPct, shield ? 1 : 0]), int.MinValue, int.MaxValue);
        }
        var (when, lifeLoss, esLoss) = rules is { HasConditionalKillRecovery: true }
            ? rules.ConditionalRecoveryOnKill(get, life, shield)
            : (new Ailing(life ? get(Stat.LifeGainedOnKillingIgnitedEnemies) : 0,
                    life ? get(Stat.RecoverPctMaximumLifeOnKillingChilledEnemy) : 0,
                    shield ? get(Stat.GainXEnergyShieldOnKillingShockedEnemy) : 0,
                    get(Stat.RecoverXManaOnKillingFrozenEnemy))
                {
                    PoisonedLifePct = life ? get(Stat.RecoverPctMaximumLifeOnKillingPoisonedEnemy) : 0,
                    LifePermyriadPerPoison = life ? get(Stat.RecoverPermyriadMaximumLifePerPoisonOnEnemyOnKill) : 0,
                    CursedLifePct = life ? get(Stat.RecoverPctMaximumLifeOnKillingCursedEnemy) : 0,
                    CursedEnergyShieldPct = shield ? get(Stat.RecoverPctMaximumEnergyShieldOnKillingCursedEnemy) : 0,
                    LifePctPerWither = life ? get(Stat.LifeGainedOnKillPerWitherStackOnSlainEnemyPct) : 0,
                },
                Math.Max(0, get(Stat.MaximumLifePctLostOnKill)),
                Math.Max(0, get(Stat.MaximumEnergyShieldPctLostOnKill)));
        return new(flatLife, lifePct, mana, manaPct, es, esPct)
        {
            When = when,
            LifeLossPct = lifeLoss,
            EnergyShieldLossPct = esLoss,
            FullLifeChance = life ? get(Stat.RecoverMaximumLifeOnEnemyKilledChancePct) : 0,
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
            _ = AreaFrames.Start(() => PlayerDiedAtEpoch(player, "death from life lost on kill", deathEpoch,
                cause: DeathCause.LifeLostOnKill));
    }

    static KillRecovery ResolveKillRecovery(KillRecovery recovery, SpawnedMonster m, double now, bool allowLife,
        TinctureKillBonus? tincture, Random random, out int poisonStacks)
    {
        // The corpse keeps its killing hit's ailments (wiki Ailment: they count as killing an affected enemy); a
        // shattered one kept only that it was frozen.
        var k = recovery.For(m.Ignites.IgnitedAt(now) || m.Ignites.DiedBurning,
            m.ChilledAtDeath ?? m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
            m.ShockedAtDeath ?? m.Ailments.ShockedAtDeath(now), m.FrozenAtDeath ?? m.Ailments.FrozenAtDeath(now));
        var conditions = recovery.When;
        if (m.CursedAtDeath)
            k = k with
            {
                LifePct = ActorScale.Saturate((long)k.LifePct + conditions.CursedLifePct),
                EnergyShieldPct = ActorScale.Saturate((long)k.EnergyShieldPct + conditions.CursedEnergyShieldPct),
            };
        poisonStacks = conditions.PoisonedLifePct != 0 || conditions.LifePermyriadPerPoison != 0
            ? m.Poisons.StacksAtDeath(now) : 0;
        if (poisonStacks > 0)
            k = k with { LifePct = ActorScale.Saturate((long)k.LifePct + conditions.PoisonedLifePct) };
        if (conditions.LifePctPerWither != 0 && m.WitherStacksAtDeath > 0)
            k = k with { LifePct = ActorScale.Saturate((long)k.LifePct + (long)m.WitherStacksAtDeath * conditions.LifePctPerWither) };
        // The curse can transfer before the kill event finishes.
        var curses = m.CurseStatsAtDeath ?? m.ExistingCurses?.StatsAt(now);
        k = k with
        {
            Life = allowLife
                ? ActorScale.Saturate((long)k.Life + (curses?.GetValueOrDefault(Stat.LifeGrantedWhenKilled) ?? 0) + (tincture?.Life ?? 0))
                : k.Life,
            Mana = ActorScale.Saturate((long)k.Mana + (curses?.GetValueOrDefault(Stat.ManaGrantedWhenKilled) ?? 0) + (tincture?.Mana ?? 0)),
        };
        if (k.FullLifeChance > 0 && GameServer.Core.World.RandomRolls.Chance(k.FullLifeChance, 100, random))
            k = k with { LifePct = Math.Max(k.LifePct, 100) };
        return k;
    }

    static double KillLifeChange(KillRecovery k, uint maximum, int perPoison, int poisonStacks, int medallionPct = 0)
    {
        return perPoison == 0 || poisonStacks == 0
            ? Math.Floor(k.Life + maximum * (double)(k.LifePct + medallionPct) / 100)
            : (double)decimal.Floor(k.Life + maximum
                * ((k.LifePct + (decimal)medallionPct) * 100m + poisonStacks * (decimal)perPoison) / 10_000m);
    }

    static int? RecoverOnKill(Player player, SpawnedMonster m, TinctureKillBonus? tincture)
    {
        using var recoverySource = RecoverySourceScope.Enter("onKill");
        var session = LeechOf(player);
        if (player.PlayerLife == 0) return null;
        uint life = player.PlayerLife, mana = player.PlayerMana;
        // Raised once every pool is written, so a listener's spend (of any pool) is kept; what is sent and whether the
        // player died follow what the listeners left.
        var reports = RecoveryReport.Defer();
        int? deathEpoch;
        try { deathEpoch = ApplyKillRecovery(player, m, tincture, session); }
        finally { reports.Detach().Publish(); }
        // Sent with the next vitals update, as instant leech is.
        session.InstantLifeChanged |= life != player.PlayerLife;
        session.InstantManaChanged |= mana != player.PlayerMana;
        if (deathEpoch is not null || player.PlayerLife != 0) return deathEpoch;
        return RecoveryListenerDeath(player);
    }

    // A recovery listener (PlayerRecovered) left no Life once the work's own pool writes were done: the player dies as
    // that work's own lethal loss would kill them, once. The epoch to notify (PlayerDiedAtEpoch), or null when the
    // listener also processed the death (PlayerDied already notified it at the current epoch: a new epoch would let the
    // same death be processed again), or when the work's output guard has ended (PlayerDiedAtEpoch would refuse the
    // notification: nothing is applied, and the posted check below, which runs outside that guard, kills them).
    static int? RecoveryListenerDeath(Player player) =>
        player.DeathNotificationEpoch == player.IncomingHitEpoch
            || Program.ProjectileOutputGuard.Value is { } guard && !guard() ? null : KillRecoveryDeath(player);

    static async Task ListenerDeathCheck(Player player)
    {
        int? epoch;
        using (ProjectileMutation(player, advance: false))
            epoch = CurrentGameWork && player.PlayerLife == 0 && !player.Closed && !player.LeavingArea
                ? RecoveryListenerDeath(player) : null;
        if (epoch is int e) await PlayerDiedAtEpoch(player, "death from a recovery listener", e);
    }

    // The posted check: a frame later, so it must not inherit the async-local state of the work that raised the report
    // (its output guard, acting player, update context, view, recovery and damage source: they may have ended by then,
    // a peer's player updates, a projectile). It starts with none, as the area's other posted work does.
    static Task PostListenerDeathCheck(Player player)
    {
        if (ExecutionContext.IsFlowSuppressed()) return player.Frames.Run(() => ListenerDeathCheck(player));
        using (ExecutionContext.SuppressFlow()) return player.Frames.Run(() => ListenerDeathCheck(player));
    }

    // Raises the recovery a flask use or tincture activation held (RecoveryReport.Defer) once its flask-bar gate is
    // released. A listener that left no Life of a living player kills them, as a lethal use does: inline in the area's
    // frame (the use's own check), else posted. A use whose guard has already ended would be refused inline, so its
    // check is posted too.
    static async Task PublishFlaskRecovery(Player player, RecoveryReport.PendingRecoveries recovered)
    {
        uint life = player.PlayerLife;
        recovered.Publish();
        if (life == 0 || player.PlayerLife != 0) return;
        if (player.Area.Owned && (Program.ProjectileOutputGuard.Value is not { } guard || guard()))
            await ListenerDeathCheck(player);
        else await PostListenerDeathCheck(player);
    }

    // Every other recovery report (RecoveryReport.ListenerLeftNoLife): a listener left no Life of a living player. The
    // check runs in the area's frame once the work that raised the report is done (and its combat lock released), so a
    // later write of that work, or its own death check, comes first; the player then dies once, as above.
    static readonly Action<Player> ListenerLeftNoLife = player => _ = PostListenerDeathCheck(player);

    /// <summary>Lets a recovery listener that leaves no Life kill the player on every recovery path (installed with the
    /// module's joining hooks).</summary>
    public static IDisposable InstallRecoveryListenerDeath()
    {
        Volatile.Write(ref RecoveryReport.ListenerLeftNoLife, ListenerLeftNoLife);
        return new RecoveryListenerDeathRelease();
    }

    sealed class RecoveryListenerDeathRelease : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref RecoveryReport.ListenerLeftNoLife, null,
            ListenerLeftNoLife);
    }

    static int KillRecoveryDeath(Player player)
    {
        player.InvalidateIncomingHits();
        ClearWardBreakOnDeath(player);
        RecordHardcoreDeath(player);
        return player.IncomingHitEpoch;
    }

    static int? ApplyKillRecovery(Player player, SpawnedMonster m, TinctureKillBonus? tincture, LeechSession session)
    {
        double now = ProjectileWorldTime(player);
        var k = ResolveKillRecovery(session.OnKill, m, now, session.RecoversLife && !session.LifeGainOnHitBlocked,
            tincture, AreaRng(player), out int poisonStacks);
        static double Amount(int flat, int pct, uint maximum) => Math.Floor(flat + maximum * (double)pct / 100);
        uint life = player.PlayerLife, mana = player.PlayerMana;
        int medallionPct = session.RecoversLife && !session.LifeGainOnHitBlocked ? BloodsoakedRecoveryPct(player, attackHit: false) : 0;
        double lifeChange = KillLifeChange(k, player.PlayerMaxLife, session.OnKill.When.LifePermyriadPerPoison,
            poisonStacks, medallionPct);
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
        if (player.PlayerLife == 0) return KillRecoveryDeath(player);
        if (!ManaRecoveryBlocked(player, ProjectileWorldTime(player)))
        {
            double manaGain = Math.Max(0, Amount(k.Mana, k.ManaPct, player.Pools.Mana));
            player.PlayerMana = RecoveryPool.Advance(mana, (uint)UnreservedMana(player), manaGain,
                ref session.ManaInstantCarry);
            RecoveryReport.Pool(player, "mana", RecoverySourceScope.Current, mana, player.PlayerMana, manaGain,
                (uint)UnreservedMana(player));
        }
        double shieldGain = Amount(k.EnergyShield, k.EnergyShieldPct, player.EnergyShield.Maximum);
        if (shieldGain > 0) player.EnergyShield.Gain(shieldGain, EnergyShieldGainCeiling(player));
        if (life != player.PlayerLife || mana != player.PlayerMana || shieldGain > 0 || k.EnergyShieldLossPct > 0) TrimLeechLocked(player);
        return null;
    }

    /// <summary>An ailment taken off the player at once (the effect rules' "remove"), with the helpers a flask's own
    /// removal uses; <paramref name="seconds"/> of protection after it, 0 for none.</summary>
    public static void RemoveByRuleLocked(Player player, string what, double seconds, double now)
    {
        if (what == "random_ailment")
        {
            RemoveRandomAilmentLocked(player, now);
            return;
        }
        bool all = what == "ailments", elemental = all || what == "elemental";
        if (all || what == "bleeding") player.IncomingAilments.RemoveOrProtectBleeding(now, seconds);
        if (all || what == "poison") player.IncomingAilments.RemoveOrProtectPoison(now, seconds);
        if ((all || what == "corrupted_blood") && CorruptedBloodStacks(player, now) > 0) RemoveCorruptedBlood(player, now, seconds);
        if ((elemental || what == "chill_freeze") && player.ElementalAilments.RemoveOrProtectChillFreeze(now, seconds))
        {
            player.FreezeHeldUntil = player.ElementalAilments.ActionHeldUntil(now);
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
        double now = ProjectileWorldTime(player);
        double Amount(uint maximum) => Math.Max(0, Math.Floor(flat + maximum * percent / 100));
        switch (pool)
        {
            case "life":
                uint life = player.PlayerLife;
                if (lose)
                {
                    player.PlayerLife = (uint)Math.Max(1, life - Math.Min(life - 1, Amount(player.PlayerMaxLife)));
                    if (player.PlayerLife != life)
                    {
                        uint maximum = player.PlayerMaxLife;
                        if (maximum > 0 && (life >= maximum && player.PlayerLife < maximum
                            || (long)life * 2 > maximum && (long)player.PlayerLife * 2 <= maximum))
                        {
                            EnsureConditionalItemPools(player);
                            player.AuraStatsDirty = true;
                        }
                        player.Frames.Area?.Life.Resend(player);
                    }
                }
                else if (!LifeRecovery.NonLeechBlocked(RawStatSourceValues(player).GetValueOrDefault))
                    player.PlayerLife = PetrifiedBlood.RecoverLife(player, life, Amount(player.PlayerMaxLife), ref session.LifeInstantCarry, minimum: 1);
                TrimLeechLocked(player);
                session.InstantLifeChanged |= life != player.PlayerLife;
                break;
            case "mana":
                uint mana = player.PlayerMana;
                if (lose) player.PlayerMana = (uint)Math.Max(0, mana - Math.Min(mana, Amount(player.Pools.Mana)));
                else if (!ManaRecoveryBlocked(player, now))
                {
                    double manaGain = Amount(player.Pools.Mana);
                    player.PlayerMana = RecoveryPool.Advance(mana, (uint)UnreservedMana(player), manaGain,
                        ref session.ManaInstantCarry);
                    RecoveryReport.Pool(player, "mana", RecoverySourceScope.Current, mana, player.PlayerMana, manaGain,
                        (uint)UnreservedMana(player));
                }
                if (lose && mana != player.PlayerMana)
                {
                    uint maximum = player.Pools.Mana;
                    if (maximum > 0 && (mana >= maximum && player.PlayerMana < maximum
                        || (long)mana * 2 > maximum && (long)player.PlayerMana * 2 <= maximum))
                    {
                        EnsureConditionalItemPools(player);
                        player.AuraStatsDirty = true;
                    }
                    player.Frames.Area?.Life.Resend(player);
                }
                TrimLeechLocked(player);
                session.InstantManaChanged |= mana != player.PlayerMana;
                break;
            case "energy_shield":
                double carry = 0;
                if (lose) player.EnergyShield.Lose(Amount(player.EnergyShield.Maximum), ref carry);
                else
                {
                    var stats = RawStatSourceValues(player);
                    if (stats.GetValueOrDefault(Stat.CannotRecoverEnergyShield) == 0
                        && stats.GetValueOrDefault(Stat.NoEnergyShieldRecovery) == 0)
                        player.EnergyShield.Gain(Amount(player.EnergyShield.Maximum), EnergyShieldGainCeiling(player));
                }
                break;
        }
    }
}

using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    public static readonly Store<Player, LeechSession> LeechSessions = new();
    public static LeechSession LeechOf(Player player)
    {
        if (LeechSessions.TryGetValue(player, out var session)) return session;
        return LeechSessions.GetValue(player, static owner => CreateLeechSession(owner));
    }

    static LeechSession CreateLeechSession(Player owner) => new(owner.UtilityFlaskEffects)
    {
        LifeRemovedByFilling = (now, adrenaline, onslaught) => OnLeechFilledLocked(owner, now, adrenaline, onslaught),
    };

    static void OnLeechFilledLocked(Player player, double now, int adrenaline, int onslaught)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        if (onslaught > 0 && RandomRolls.Chance(onslaught, 100, AreaRng(player))
            && KillOnslaughtOf(player).Gain(now, 4))
        {
            MarkPlayerStats(player, PlayerStatStep.Onslaught);
            PresentStats(player);
        }
        if (adrenaline > 0 && RandomRolls.Chance(adrenaline, 100, AreaRng(player))
            && player.WardBreak.GrantAdrenaline(now, 2000, Stat.ChanceToGainAdrenalineFor2SecondsOnLeechRemovedByFillingUnreservedLifePct))
        {
            ApplyOnGainAdrenalineEffectsLocked(player, now, PlayerStatValues(player));
            EnsureWardBreakPools(player);
            MarkPlayerStats(player, PlayerStatStep.Sources);
            PresentStats(player);
        }
    }

    // Invisible BuffDefinitions rows for the leech overlay on the life, mana and energy-shield orbs.
    const ushort LifeLeechBuffRow = 39, ManaLeechBuffRow = 38, EnergyShieldLeechBuffRow = 40;

    public static (bool Life, bool Mana, bool EnergyShield, bool FullEnergyShield) LeechContext(Player player)
    {
        TrimLeechLocked(player);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return default;
        double now = ProjectileWorldTime(player);
        var session = LeechOf(player);
        var active = session.Active(now);
        // A step that reads it runs again when a leech stops on its own.
        if (session.NextChangeAt(now) is double stops) StatsChangeAt(stops, () => ProjectileWorldTime(player));
        return (active.Life, active.Mana, active.EnergyShield, player.EnergyShield.Full);
    }

    public static void WithLeechConditions(Player player, StatMap stats)
    {
        var state = LeechContext(player);
        foreach (var (name, active) in new[] { (Stat.IsLifeLeeching, state.Life), (Stat.IsManaLeeching, state.Mana),
            (Stat.IsEsLeeching, state.EnergyShield), (Stat.IsLeeching, state.Life || state.Mana || state.EnergyShield),
            (Stat.OnFullEnergyShield, state.FullEnergyShield) })
            if (name is var key) stats[key] = active ? 1 : 0;
    }

    // "X% increased Attack Speed while Leeching" (Endless Hunger): the client's increased attack speed sum (0x142704be0)
    // adds it while is_leeching. The server sends the final main-hand value, so it joins there.
    public static int LeechingAttackSpeed(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        var state = LeechContext(player);
        return (state.Life || state.Mana || state.EnergyShield) && Stat.AttackSpeedPlusPctWhileLeeching is var key
            ? stats.GetValueOrDefault(key) : 0;
    }

    // Endless Hunger's two "while Leeching" defences, on the final flags the server sends and reads (client 0x1427e17d0:
    // cannot_be_stunned_while_leeching and is_leeching; 0x142896810 the same for virtual_unaffected_by_bleeding).
    public static void WithLeechingDefences(StatMap stats)
    {
        int Get(uint k) => stats.GetValueOrDefault(k);
        bool leeching = Get(Stat.IsLeeching) != 0;
        if (Stat.CannotBeStunned is var stun
            && leeching && Get(Stat.CannotBeStunnedWhileLeeching) != 0) stats[stun] = 1;
        if (Stat.VirtualUnaffectedByBleeding is var bleed)
            stats[bleed] = Get(Stat.BaseUnaffectedByBleeding) != 0 || leeching && Get(Stat.UnaffectedByBleedingWhileLeeching) != 0
                ? 1 : 0;
    }

    public static void ConfigureLeech(Player player, Func<uint, int> get, bool onLowLife,
        IReadOnlyDictionary<uint, int>? replacements = null)
    {
        int? Replacement(uint key) => replacements is not null && replacements.TryGetValue(key, out int value) ? value : null;
        int claws = (WeaponIdentity.CountsAs(ActiveMainHand(player), ItemsFor(player).Mods, "Claw") ? 1 : 0)
            + (WeaponIdentity.CountsAs(ActiveOffHand(player), ItemsFor(player).Mods, "Claw") ? 1 : 0);
        double now = ProjectileWorldTime(player);
        var session = LeechOf(player);
        long lifeLeechCap = 0;
        bool redirects = false;
        foreach (var link in player.Links.All)
        {
            if (VampiricPlayerAt(player, link, now) is null && VampiricMinionAt(player, link, now) is null) continue;
            redirects = true;
            lifeLeechCap = Math.Max(lifeLeechCap, ScaledLinkStat(link, Stat.RemoraLinkGrantsMaximumLifeLeechRatePctPerMinute,
                LinkBuffEffectPercentForLink(player, link, get)));
        }
        int WithVampiricCap(uint key) => key != Stat.MaximumLifeLeechRatePctPerMinute
            ? get(key) : ActorScale.Saturate(get(key) + lifeLeechCap);
        int reserveCoefficient = get(Stat.MaximumLifeLeechAmountPerLeechPlusPctPer5PctLifeReserved);
        int reservedLife = reserveCoefficient == 0 ? 0 : LifeReservationFor(player, player.Auras.Values).Reserved;
        session.SetLifeRecoveryRedirected(now, redirects);
        session.Configure(now,
            LeechLimits.Resolve(WithVampiricCap, player.Pools.Life, player.Pools.Mana, player.Pools.EnergyShield,
                Replacement, onLowLife, reservedLife),
            get, Replacement, claws);
        session.OnKill = KillRecovery.From(get, player.Pools.Level, ItemEffectRules.Enabled ? ItemEffectRules.For(player) : null);
        TrimLeechLocked(player);
    }

    // Pool commits (including instant flasks/block gains) cannot leave ordinary leech alive until the next tick.
    public static void TrimLeechLocked(Player player)
    {
        double now = ProjectileWorldTime(player);
        if (player.PlayerLife == 0) LeechOf(player).Clear(now);
        else
        {
            var session = LeechOf(player);
            session.SetLifeRecoveryRedirected(now, HasVampiricRecipient(player, now));
            session.ClearFull(now, player.PlayerLife >= LifeCap(player),
                player.PlayerMana >= UnreservedMana(player), player.EnergyShield.Current >= player.EnergyShield.Maximum);
            SettleFullManaLocked(player, ResourceEffectsTime(player));
        }
    }

    public static LeechSources HitLeechSources(IReadOnlyDictionary<uint, int> player, bool attack,
        IReadOnlyDictionary<uint, int>? own = null, IReadOnlyDictionary<uint, int>? local = null, bool melee = false,
        bool secondary = false)
    {
        int Get(uint key) => (int)Math.Clamp((long)player.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0), int.MinValue, int.MaxValue);
        return LeechSources.From(Get, attack, name => local?.GetValueOrDefault(name) ?? 0, secondary: secondary) with { Melee = melee };
    }

    internal static LeechSources? SecondaryHitLeechSources(IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? own = null)
    {
        int Get(uint key) => ActorScale.Saturate((long)player.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0));
        var life = LeechSources.Coefficients("life", Get, attack: null, local: null);
        var mana = LeechSources.Coefficients("mana", Get, attack: null, local: null);
        var shield = LeechSources.Coefficients("energy_shield", Get, attack: null, local: null);
        int overkill = Math.Max(0, Get(Stat.LifeLeechOnOverkillDamagePct));
        int vsShocked = Math.Max(0, Get(Stat.BaseLifeLeechPermyriadVsShockedEnemies));
        int vsCursed = Math.Max(0, Get(Stat.LifeLeechPermyriadVsCursedEnemies));
        int vsFrozen = Math.Max(0, Get(Stat.EnergyShieldLeechPermyriadVsFrozenEnemies));
        int frozenLife = Math.Max(0, Get(Stat.BaseLifeLeechPermyriadVsFrozenEnemies));
        int frozenMana = Math.Max(0, Get(Stat.ManaLeechPermyriadVsFrozenEnemies));
        int criticalLife = Math.Max(0, Get(Stat.LifeLeechPermyriadOnCrit));
        int onBleed = Math.Max(0, Get(Stat.LifeGainedOnBleedingEnemyHit));
        int onTaunt = Math.Max(0, Get(Stat.ManaGainedOnHittingTauntedEnemy));
        int vitality = Math.Max(0, Get(Stat.LifeGainPerTargetHitWhileAffectedByVitality));
        int discipline = Math.Max(0, Get(Stat.EnergyShieldGainPerTargetHitWhileAffectedByDiscipline));
        int elemental = Math.Max(0, Get(Stat.LifeLeechPermyriadFromElementalDamageAgainstEnemiesWithElementalStatusAilments));
        int fireHit = Math.Max(0, Get(Stat.EnergyShieldLeechIfHitIsAtLeast25PctFireDamagePermyriad));
        return elemental == 0 && fireHit == 0 && onBleed == 0 && onTaunt == 0 && vitality == 0 && discipline == 0
            && life.IsZero && mana.IsZero && shield.IsZero && overkill == 0 && vsShocked == 0 && vsCursed == 0 && vsFrozen == 0
            && frozenLife == 0 && frozenMana == 0 && criticalLife == 0
            ? null : new(life, mana, shield)
            {
                LifeLeechUsesChaosDamage = Get(Stat.LifeLeechUsesChaosDamage) != 0,
                ElementalLifeLeechVsAilments = elemental, ShieldLeechOnFireHit = fireHit,
                LifeOnBleedingHit = onBleed, ManaOnTauntedHit = onTaunt, GainOnHit = (vitality, 0, discipline),
                NoLifeLeechOnCritical = Get(Stat.CannotLeechLifeFromCriticalStrikes) != 0,
                OverkillLifePct = overkill, LifeLeechVsShocked = vsShocked,
                LifeLeechVsCursed = vsCursed, EnergyShieldLeechVsFrozen = vsFrozen,
                LifeLeechVsFrozen = frozenLife, ManaLeechVsFrozen = frozenMana, LifeLeechOnCritical = criticalLife,
            };
    }

    // Invoke only inside an accepted direct-hit transaction, after evasion/block and before impale reflection.
    public static void LeechOnHitLocked(Player player, SpawnedMonster target, DamagePacket taken,
        int directDamage, LeechSources sources) => LeechOnHitTargetLocked(player, target, taken, directDamage, sources, targetId: 0);

    internal static void LeechOnHitLocked(Player player, SpawnedMonster target, DamagePacket taken,
        int directDamage, LeechSources sources, bool critical) =>
        LeechOnHitTargetLocked(player, target, taken, directDamage, sources, targetId: 0, critical: critical);

    static void LeechOnHitTargetLocked(Player player, SpawnedMonster target, DamagePacket taken,
        int directDamage, LeechSources sources, uint targetId, bool critical = false, bool? sourcesZero = null)
    {
        using var recoverySource = RecoverySourceScope.Enter("leech");
        if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return;
        bool zeroAndIdle = (sourcesZero ?? sources.IsZero)
            && (!LeechSessions.TryGetValue(player, out var idle) || idle.IsIdle);
        if (zeroAndIdle && player.Links.All.Count == 0) return;
        double now = ProjectileWorldTime(player);
        if (zeroAndIdle && !HasVampiricRecipient(player, now)) return;
        var (extraLife, extraMana, extraEs) = sources.TargetBonuses(target, now);
        var gain = sources.GainOnHit;
        if (sources.Attack && target.HasCurses)
        {
            var curses = target.Curses.StatsAt(now);
            extraLife += Math.Max(0, curses.GetValueOrDefault(Stat.LifeLeechOnAnyDamageWhenHitByAttackPermyriad));
            extraMana += Math.Max(0, curses.GetValueOrDefault(Stat.ManaLeechOnAnyDamageWhenHitByAttackPermyriad));
            gain.Life += curses.GetValueOrDefault(Stat.LifeGrantedWhenHitByAttacks);
            gain.Mana += curses.GetValueOrDefault(Stat.ManaGrantedWhenHitByAttacks);
        }
        var amounts = sources.TargetAmounts(target, now, taken, directDamage, extraLife, extraMana, extraEs);
        if (directDamage > 0 && taken.MinTotal > 0)
        {
            double lifeDirect = sources.LifeLeechUsesChaosDamage
                ? directDamage * (taken[DamageType.Chaos].Min / taken.MinTotal) : directDamage;
            if (critical && sources.LifeLeechOnAttackCritical > 0)
                amounts.Life += lifeDirect * (sources.LifeLeechOnAttackCritical / 10000d);
            if (critical && sources.LifeLeechOnCritical > 0)
                amounts.Life += lifeDirect * (sources.LifeLeechOnCritical / 10000d);
            if (sources.LifeAndManaLeechAfterKill > 0
                && player.RecentEvents.Amount(StatConditions.KilledEnemy, AreaTime(player)) > 0)
            {
                amounts.Life += lifeDirect * (sources.LifeAndManaLeechAfterKill / 10000d);
                amounts.Mana += directDamage * (sources.LifeAndManaLeechAfterKill / 10000d);
            }
        }
        // Called before the hit's damage is applied, so the target's Life is what the hit has to overkill.
        amounts.Life += sources.OverkillLife(directDamage, target.Life);
        if (critical && sources.NoLifeLeechOnCritical) amounts.Life = 0;
        var session = LeechOf(player);
        if (target.Effects[Stat.MapMonstersCannotBeLeechedFrom] != 0) amounts = default;
        else
        {
            ScaleTargetLeech(target.Effects, session.ConvertsLifeToEnergyShield, ref amounts.Life, ref amounts.EnergyShield);
            if (amounts.Mana > 0) amounts.Mana *= LeechFactor(target.Effects[Stat.ResistManaLeechPct]);
            if (target.Effects[Stat.CannotHaveLifeLeechedFrom] != 0) amounts.Life = 0;
            if (target.Effects[Stat.CannotHaveManaLeechedFrom] != 0) amounts.Mana = 0;
            if (target.Effects[Stat.CannotHaveEnergyShieldLeechedFrom] != 0)
            {
                amounts.EnergyShield = 0;
                if (session.ConvertsLifeToEnergyShield) amounts.Life = 0;
            }
        }
        if (sources.LifeOnLeechingHit > 0 && session.Active(now) is var active && (active.Life || active.Mana || active.EnergyShield))
            gain.Life = ActorScale.Saturate((long)gain.Life + sources.LifeOnLeechingHit);
        if (sources.ManaOnCursedSpellHit > 0 && target.HasCurses && target.Curses.HasActive(now))
            gain.Mana = ActorScale.Saturate((long)gain.Mana + sources.ManaOnCursedSpellHit);
        session.SetLifeRecoveryRedirected(now, HasVampiricRecipient(player, now));
        double powerInstant = sources.InstantLeechPerEnemyPower == 0 ? 0
            : (double)sources.InstantLeechPerEnemyPower * WarcryPower(target.Rarity);
        bool lifeFull = player.PlayerLife >= LifeCap(player);
        if (amounts.Life > 0 && session.LifeLeechReflectionPercent is > 0 and var reflectedPct)
            ApplyLifeLeechReflectionLocked(player, target, targetId, now, reflectedPct,
                session.LifeLeechReflection(amounts.Life, lifeFull, sources.Melee, sources.WeaponLifeLeechInstant, powerInstant, critical));
        var instant = session.HitWithWeapon(now, amounts, lifeFull,
            player.PlayerMana >= UnreservedMana(player), player.EnergyShield.Current >= player.EnergyShield.Maximum,
            sources.Attack, sources.Melee, sources.WeaponLifeLeechInstant, powerInstant, sources.WeaponManaLeechInstant, critical);
        if (instant.Life > 0 && RecoverVampiricRecipients(player, instant.Life, now)) instant.Life = 0;
        if (sources.ChanceToGain200LifeOnAttackHit > 0 && !session.LifeGainOnHitBlocked
            && RandomRolls.Chance(sources.ChanceToGain200LifeOnAttackHit, 100, AreaRng(player)))
            gain.Life = ActorScale.Saturate((long)gain.Life + 200);
        var cursedGain = sources.GainOnCursedAttackHit;
        if (sources.Attack && (cursedGain.Life > 0 || cursedGain.Mana > 0) && target.HasCurses
            && target.Curses.HasActive(now))
        {
            gain.Life = ActorScale.Saturate((long)gain.Life + cursedGain.Life);
            gain.Mana = ActorScale.Saturate((long)gain.Mana + cursedGain.Mana);
        }
        if (sources.ManaOnTauntedHit > 0 && (target.TauntedUntil > now || target.DecoyTaunt is { } taunt && taunt.Until > now))
            gain.Mana = ActorScale.Saturate((long)gain.Mana + sources.ManaOnTauntedHit);
        if (sources.LifeOnBleedingHit > 0 && target.Bleeds.IgnitedAt(now))
            gain.Life = ActorScale.Saturate((long)gain.Life + sources.LifeOnBleedingHit);
        if (sources.LifeOnIgnitedHit > 0 && target.Ignites.IgnitedAt(now))
            gain.Life = ActorScale.Saturate((long)gain.Life + sources.LifeOnIgnitedHit);
        if (sources.LifeOnElementalAilmentHit > 0)
        {
            int ailmentLifeGain = JewelRound5LifeGainOnHitFromAilments(sources.LifeOnElementalAilmentHit, target, now);
            if (ailmentLifeGain > 0) gain.Life = ActorScale.Saturate((long)gain.Life + ailmentLifeGain);
        }
        if (sources.LifeOnBlindedHit > 0)
        {
            if (targetId == 0) targetId = player.Area.Monsters.FirstOrDefault(entry => ReferenceEquals(entry.Value, target)).Key;
            if (targetId != 0 && Blinded(player, targetId, now))
                gain.Life = ActorScale.Saturate((long)gain.Life + sources.LifeOnBlindedHit);
        }
        double percentageLife = sources.Attack ? player.PlayerMaxLife * BloodsoakedRecoveryPct(player, attackHit: true) / 100d : 0;
        uint life = player.PlayerLife, mana = player.PlayerMana;
        // Instant portions and the gain per enemy hit resolve in this hit transaction, so a later enemy hit sees the
        // recovered resource. Keep sub-point recovery between hits, and discard overflow at a full pool. Petrified
        // Blood caps the actual recovery like regeneration/Recoup; the leech instance itself remains until full Life.
        // Vaal Pact blocks the life gain on hit (it is not leech); the leeched instant life still recovers. Instant
        // leech and the flat gain per hit are told apart ("leech", "onHit"): each recovers in turn through the same
        // carry, so the pool, its ceiling and the waste come out as one recovery would have, and a hit without instant
        // leech reports none. Reported once every pool is written, so a listener's change is kept and seen below
        // (RecoveryReport.ListenerLeftNoLife kills a player it left with no Life).
        using (RecoveryReport.Defer())
        {
            double lifeGain = session.RecoversLife && !session.LifeGainOnHitBlocked ? gain.Life + percentageLife : 0;
            if (instant.Life > 0)
                player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, instant.Life,
                    ref session.LifeInstantCarry, minimum: 1);
            if (lifeGain > 0 || instant.Life <= 0)
            {
                using var onHit = RecoverySourceScope.Enter("onHit");
                player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, lifeGain,
                    ref session.LifeInstantCarry, minimum: 1);
            }
            if (!ManaRecoveryBlocked(player, now))
            {
                if (instant.Mana > 0 || gain.Mana <= 0)
                {
                    uint before = player.PlayerMana;
                    player.PlayerMana = RecoveryPool.Advance(before, (uint)UnreservedMana(player), instant.Mana,
                        ref session.ManaInstantCarry);
                    RecoveryReport.Pool(player, "mana", RecoverySourceScope.Current, before, player.PlayerMana,
                        instant.Mana, (uint)UnreservedMana(player));
                }
                if (gain.Mana > 0)
                {
                    using var onHit = RecoverySourceScope.Enter("onHit");
                    uint before = player.PlayerMana;
                    player.PlayerMana = RecoveryPool.Advance(before, (uint)UnreservedMana(player), gain.Mana,
                        ref session.ManaInstantCarry);
                    RecoveryReport.Pool(player, "mana", RecoverySourceScope.Current, before, player.PlayerMana,
                        gain.Mana, (uint)UnreservedMana(player));
                }
            }
            double shieldLeech = instant.EnergyShield;
            double shieldGain = session.RecoversEnergyShield ? gain.EnergyShield : 0;
            if (shieldLeech > 0) player.EnergyShield.Gain(shieldLeech, EnergyShieldGainCeiling(player));
            if (shieldGain > 0)
            {
                using var onHit = RecoverySourceScope.Enter("onHit");
                player.EnergyShield.Gain(shieldGain, EnergyShieldGainCeiling(player));
            }
        }
        session.InstantLifeChanged |= life != player.PlayerLife;
        session.InstantManaChanged |= mana != player.PlayerMana;
        TrimLeechLocked(player);
    }

    internal static (double Life, double Mana, double EnergyShield) TakeLeechRecovery(Player player, double now,
        bool lifeFull, bool manaFull, bool shieldFull)
    {
        var session = LeechOf(player);
        session.SetLifeRecoveryRedirected(now, HasVampiricRecipient(player, now));
        session.ClearFull(now, lifeFull, manaFull, shieldFull);
        var recovery = session.TakeRecovery(now);
        if (recovery.Life > 0 && RecoverVampiricRecipients(player, recovery.Life, now, overTime: true)) recovery.Life = 0;
        return recovery;
    }

    static void LeechFromMinionDamageLocked(Player player, SpawnedMonster target, int damage, double now,
        IReadOnlyDictionary<uint, int>? ownerStats, bool zombieHit)
    {
        if (damage <= 0 || player.PlayerLife == 0 || target.Effects[Stat.MapMonstersCannotBeLeechedFrom] != 0) return;
        ownerStats ??= CharacterPlayerStats(player);
        double lifeRate = ownerStats.GetValueOrDefault(Stat.LifeLeechFromMinionDamagePct) / 100d;
        double shieldRate = 0;
        if (zombieHit)
        {
            var current = CharacterPlayerStats(player);
            if (current.GetValueOrDefault(Stat.Strength) >= 1000)
                lifeRate += current.GetValueOrDefault(Stat.ZombieDamageLeechedAsLifeToYouPermyriadIfOver1000Strength) / 10_000d;
            if (current.GetValueOrDefault(Stat.Intelligence) >= 1000)
                shieldRate = current.GetValueOrDefault(Stat.ZombieDamageLeechedAsEnergyShieldToYouPermyriadIfOver1000Intelligence) / 10_000d;
        }
        if (target.Effects[Stat.CannotHaveLifeLeechedFrom] != 0) lifeRate = 0;
        LeechFromOwnedDamageLocked(player, target, damage * lifeRate, now, damage * shieldRate);
    }

    // Capture the damage-type split before applying the hit, which may change the monster's phase or debuffs.
    static double TotemPhysicalAttackLeechRate(SpawnedMonster target, DamagePacket mitigated, bool attack,
        double now, HitTakenRules rules, IReadOnlyDictionary<uint, int> ownerStats)
    {
        if (!attack || mitigated[DamageType.Physical].Min <= 0
            || ownerStats.GetValueOrDefault(Stat.TotemPhysicalAttackDamageLeechedAsLifeToYouPermyriad) is not (> 0 and var rate))
            return 0;
        var taken = MonsterTakenComponents(target, mitigated, spell: false, now, rules);
        return taken.MinTotal > 0 ? rate * Math.Clamp(taken[DamageType.Physical].Min / taken.MinTotal, 0, 1) : 0;
    }

    static void LeechFromTotemHitLocked(Player player, SpawnedMonster target, int damage, double now,
        IReadOnlyDictionary<uint, int> ownerStats, bool critical, double physicalAttackLeechRate = 0, string? effectId = null)
    {
        if (target.Effects[Stat.MapMonstersCannotBeLeechedFrom] != 0) return;
        double rate = ownerStats.GetValueOrDefault(Stat.TotemDamageLeechedAsLifeToYouPermyriad) + physicalAttackLeechRate;
        int esRate = AncestorTotemEsLeechPermyriad(effectId, ownerStats);
        if ((rate <= 0 && esRate <= 0) || damage <= 0 || !target.Hostile || target.Invulnerable || player.PlayerLife == 0)
            return;
        double life = target.Effects[Stat.CannotHaveLifeLeechedFrom] != 0
            || critical && ownerStats.GetValueOrDefault(Stat.CannotLeechLifeFromCriticalStrikes) != 0
            ? 0 : damage * (Math.Max(0, rate) / 10000d);
        double shield = damage * (esRate / 10000d);
        LeechFromOwnedDamageLocked(player, target, life, now, shield: shield);
    }

    static double LeechFactor(int resistance) => Math.Max(0, 100d - resistance) / 100;

    static void ScaleTargetLeech(MonsterModEffects effects, bool converted, ref double life, ref double shield)
    {
        if (life > 0) life *= LeechFactor(effects[Stat.ResistLifeLeechPct]);
        // Converted Life also respects the target's ES restriction, as for full immunity.
        if (shield <= 0 && !(converted && life > 0)) return;
        double factor = LeechFactor(effects[Stat.ResistEnergyShieldLeechPct]);
        shield *= factor;
        if (converted) life *= factor;
    }

    static void LeechFromOwnedDamageLocked(Player player, SpawnedMonster target, double life, double now, double shield = 0)
    {
        if (life <= 0 && shield <= 0) return;
        var session = LeechOf(player);
        if (target.Effects[Stat.CannotHaveEnergyShieldLeechedFrom] != 0)
        {
            shield = 0;
            if (session.ConvertsLifeToEnergyShield) life = 0;
        }
        ScaleTargetLeech(target.Effects, session.ConvertsLifeToEnergyShield, ref life, ref shield);
        if (life > 0 || shield > 0) ApplyOwnedLeechLocked(player, session, Math.Max(0, life), 0, now, Math.Max(0, shield));
    }

    // Applies amounts already resolved by a minion hit or a corpse meal. The leech session handles conversion and limits.
    static void ApplyOwnedLeechLocked(Player player, LeechSession session, double life, double mana, double now,
        double shield = 0, int increasedPerSecond = 0)
    {
        using var recoverySource = RecoverySourceScope.Enter("leech");
        uint manaCap = (uint)UnreservedMana(player);
        session.SetLifeRecoveryRedirected(now, HasVampiricRecipient(player, now));
        var instant = session.OwnedLeech(now, (life, mana, shield),
            player.PlayerLife >= LifeCap(player), player.PlayerMana >= manaCap,
            player.EnergyShield.Current >= player.EnergyShield.Maximum, increasedPerSecond);
        uint lifeBefore = player.PlayerLife, manaBefore = player.PlayerMana;
        // Reported once every pool is written and before the dirty flags and the trim below, so a listener's change to
        // a pool is kept, marked for the resource step and trimmed like the sibling hit leech does.
        using (RecoveryReport.Defer())
        {
            if (instant.Life > 0 && !RecoverVampiricRecipients(player, instant.Life, now))
                player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, instant.Life,
                    ref session.LifeInstantCarry, minimum: 1);
            if (instant.Mana > 0 && !ManaRecoveryBlocked(player, now))
            {
                uint before = player.PlayerMana;
                player.PlayerMana = RecoveryPool.Advance(before, manaCap, instant.Mana, ref session.ManaInstantCarry);
                RecoveryReport.Pool(player, "mana", RecoverySourceScope.Current, before, player.PlayerMana,
                    instant.Mana, (uint)UnreservedMana(player));
            }
            if (instant.EnergyShield > 0)
                player.EnergyShield.Gain(instant.EnergyShield, EnergyShieldGainCeiling(player));
        }
        session.InstantLifeChanged |= lifeBefore != player.PlayerLife;
        session.InstantManaChanged |= manaBefore != player.PlayerMana;
        TrimLeechLocked(player);
    }

    /// <summary>
    /// The invisible life/mana/energy-shield leech recovery buffs the client draws on the resource orbs. Each buff
    /// carries the full current recovery per minute and its is-*-leeching flag. The rate is deliberately not reduced
    /// by Petrified Blood's Low Life recovery cap: the orb shows the leech's full potential while the server caps the
    /// actual pool update.
    /// </summary>
    public static byte[]? LeechBuffPresentation(Player player)
    {
        double now = ProjectileWorldTime(player);
        var display = LeechOf(player).Display(now);
        var state = player.LeechDisplay;
        var packets = new List<byte[]>();
        Sync(display.Life, LifeLeechBuffRow, ref state.LifeBuff, ref state.LifePerMinute, ref state.LifeExpiry);
        Sync(display.Mana, ManaLeechBuffRow, ref state.ManaBuff, ref state.ManaPerMinute, ref state.ManaExpiry);
        Sync(display.EnergyShield, EnergyShieldLeechBuffRow, ref state.EnergyShieldBuff,
            ref state.EnergyShieldPerMinute, ref state.EnergyShieldExpiry);
        return packets.Count == 0 ? null : [.. packets.SelectMany(packet => packet)];

        void Sync(LeechRecoveryState.DisplayState value, ushort row, ref ushort buff, ref int perMinute,
            ref double expiry)
        {
            bool show = value.PerMinute > 0 && value.Expiry > now;
            if (!show)
            {
                if (buff != 0)
                {
                    player.Area.Buffs.Clear(player.Id, row, player.Id);
                    buff = 0;
                    perMinute = 0;
                    expiry = 0;
                }
                return;
            }
            if (buff != 0 && perMinute == value.PerMinute && expiry == value.Expiry) return;
            buff = 1;
            player.Area.Buffs.Set(player.Id, new(row, player.Id, Values: [(uint)Math.Min(value.PerMinute, int.MaxValue), 1u],
                U68: Buff.Seconds(value.Expiry - now)));
            perMinute = value.PerMinute;
            expiry = value.Expiry;
        }
    }

    // A stat presentation: on a granted or removed instance (DisplayChanged), and when the next one ends.
    public static Task SendLeechBuffs(Player player)
    {
        double now = ProjectileWorldTime(player);
        if (LeechOf(player).NextExpiry(now) is double expires) PresentIn(player, expires - now);
        return Send(player, [], null, atGate: () =>
        {
            if (player.Closed || player.LeavingArea || player.RageRetired
                || (!player.Connection.PlayerObjectCreated && !player.Connection.PlayerSent)) return null;
            return LeechBuffPresentation(player);
        });
    }
}

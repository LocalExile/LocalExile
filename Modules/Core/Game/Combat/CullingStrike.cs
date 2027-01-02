using GameServer.Core.Protocol.Instance;

// Culling Strike: a hit that leaves an enemy at or below a share of its maximum Life kills it (poedb SupportCullingStrike:
// "Kill Enemies that have 10% Life or lower when Hit by Supported Skills"). The client's hit logic never reads these
// stats, so the server owns the kill and the death goes out the usual way.
public static partial class Game
{
    static readonly string[] CullingStrikeThresholdInputs = ["max_life", "cull_pct"];

    // Threshold: the highest share that applies to this hit, in percent (0: no culling). RecoverLifePct: the support's
    // quality, "Recover (0-2)% of Life when Supported Skills Cull an Enemy". NormalMagicThreshold: Cull the Weak's share,
    // which only normal and magic enemies are culled at. CannotKill: Pacifism, whose hits leave the enemy at 1 Life.
    public readonly record struct Cull(int Threshold, int RecoverLifePct, int NormalMagicThreshold = 0, bool CannotKill = false)
    {
        public bool AgainstBleedingWithWeapon { get; init; }
        internal bool CriticalStrike { get; init; }
        internal bool ShatterFrozen { get; init; }
        internal bool Proxy { get; init; }
        internal bool OnlyKillsFrozen { get; init; }
        internal bool SkipConditionalCull { get; init; }
        internal bool GrantPowerChargeOnCull { get; init; }
        internal GolemState.Golem? MinionRecipient { get; init; }

        internal bool PreventsKill(SpawnedMonster target, double now) =>
            CannotKill || OnlyKillsFrozen && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) <= 0;

        internal Cull WithAllyCull(Cull ally) => this with { Threshold = Math.Max(Threshold, ally.Threshold), Proxy = true };

        internal Cull WithHand(IReadOnlyDictionary<uint, int> stats, AttackHand? hand)
        {
            if (hand is null) return this;
            bool bleed = hand != AttackHand.Off && stats.GetValueOrDefault(Stat.MainHandCullingStrikeVsBleedingEnemies) != 0
                || hand != AttackHand.Main && stats.GetValueOrDefault(Stat.OffHandCullingStrikeVsBleedingEnemies) != 0;
            return bleed ? this with { AgainstBleedingWithWeapon = true } : this;
        }

        public Cull WithWeapon(IReadOnlyDictionary<uint, int>? local)
        {
            if (local is null) return this;
            bool againstBleeding = local.GetValueOrDefault(Stat.LocalCullingStrikeVsBleedingEnemies) != 0;
            int critThreshold = CriticalStrike && local.GetValueOrDefault(Stat.LocalCritsHaveCullingStrike) != 0 ? 10 : 0;
            return !againstBleeding && critThreshold <= Threshold ? this : this with
            {
                AgainstBleedingWithWeapon = againstBleeding || AgainstBleedingWithWeapon,
                Threshold = Math.Max(Threshold, critThreshold),
            };
        }

        // The character's stats and the skill's own (support gems included); pass them apart, not merged.
        public static Cull Of(IReadOnlyDictionary<uint, int>? player, IReadOnlyDictionary<uint, int>? skill, bool critical,
            bool spell) => Of(player, skill, critical, spell, weaponHit: !spell);

        internal static Cull Of(IReadOnlyDictionary<uint, int>? player, IReadOnlyDictionary<uint, int>? skill, bool critical,
            bool spell, bool weaponHit, bool bowAttack = false)
        {
            int Get(uint k) => (player?.GetValueOrDefault(k) ?? 0) + (skill?.GetValueOrDefault(k) ?? 0);
            int threshold = Get(Stat.KillEnemyOnHitIfUnder20PctLife) > 0 ? 20
                : Get(Stat.KillEnemyOnHitIfUnder15PctLife) > 0 ? 15
                : Get(Stat.KillEnemyOnHitIfUnder10PctLife) > 0 || critical && Get(Stat.CritsHaveCullingStrike) > 0
                    || spell && Get(Stat.SpellsHaveCullingStrike) > 0
                    || bowAttack && Get(Stat.BowAttacksHaveCullingStrike) > 0
                    || weaponHit && Get(Stat.CullingStrikeWithTincturedWeapons) > 0 && Get(Stat.TinctureApplied) > 0 ? 10 : 0;
            // "Kill Normal or Magic Enemies that have X% Life or lower when Hit by Supported Skills" (Cull the Weak).
            int normalMagic = Math.Clamp(Get(Stat.KillNormalOrMagicEnemyOnHitIfUnderXPctLife), 0, 100);
            bool cannotKill = Get(Stat.HitsCannotKillEnemies) != 0;
            // Southbound: "Your Hits can only Kill Frozen Enemies". The target's state is read when the hit lands.
            bool onlyKillsFrozen = Get(Stat.HitsCanOnlyKillFrozenEnemies) > 0;
            bool conditionalCull = Get(Stat.CullingStrikeOnBurningEnemies) != 0
                || Get(Stat.CullingStrikeOnFrozenEnemies) != 0 || Get(Stat.CullingStrikeVsCursedEnemies) != 0
                || Get(Stat.CullingStrikeVsMarkedEnemy) != 0 || Get(Stat.CullingStrikeOnEnemiesAffectedByPoachersMark) != 0
                || Get(Stat.CulledIfHitWhileUnder10PctLife) != 0;
            return new Cull(threshold, Get(Stat.RecoverPctMaximumLifeOnCull), normalMagic, cannotKill)
                {
                    CriticalStrike = critical && weaponHit,
                    GrantPowerChargeOnCull = skill?.GetValueOrDefault(Stat.PowerSiphonFireAtAllTargets) > 0,
                    OnlyKillsFrozen = onlyKillsFrozen,
                    SkipConditionalCull = !conditionalCull,
                };
        }
    }

    static Cull MinionIgniteKillRule(IReadOnlyDictionary<uint, int> owner, SpawnedMonster target, double now) =>
        new(0, 0, CannotKill: owner.GetValueOrDefault(Stat.MinionsHitsCanOnlyKillIgnitedEnemies) != 0
            && !target.Ignites.IgnitedAt(now));

    internal enum FloorDamageKind : byte { Unowned, Direct, Proxy, PoisonDot }

    internal readonly record struct FloorDamageSource(FloorDamageKind Kind, Player? Source = null)
    {
        public static readonly FloorDamageSource Unowned = new(FloorDamageKind.Unowned);
        public static readonly FloorDamageSource PoisonDot = new(FloorDamageKind.PoisonDot);
        public static FloorDamageSource Direct(Player? source) => new(FloorDamageKind.Direct, source);
        public static FloorDamageSource Proxy(Player? source) => new(FloorDamageKind.Proxy, source);
    }

    // Set synchronously around hit / non-player / DoT calls into TakeOwnerDamageLocked so non-lethal floor callbacks
    // (such as Legion stasis breakout) know the exact damage source without changing public signatures.
    [ThreadStatic] static FloorDamageSource currentFloorDamageSource;

    internal ref struct FloorDamageScope
    {
        readonly FloorDamageSource previous;
        public FloorDamageScope(FloorDamageSource source)
        {
            previous = currentFloorDamageSource;
            currentFloorDamageSource = source;
        }
        public void Dispose() => currentFloorDamageSource = previous;
    }

    // The hit's own damage, then the cull. A boss stage this hit starts, or one still running, keeps the boss alive.
    public static (uint Life, bool StageStarts) TakeOwnerHitLocked(Player player, SpawnedMonster m, int damage, Cull cull,
        bool? rampageSource = null, IReadOnlyDictionary<uint, int>? playerStats = null,
        IReadOnlyDictionary<uint, int>? cullPlayer = null)
    {
        if (!m.Contagion.Idle && m is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
            && m.Effects[Stat.BaseCannotBeDamaged] == 0)
            ContagionSpreadOnHitLocked(player, m, ProjectileWorldTime(player));
        m.LastHitBy = player;
        if ((cull.CannotKill || cull.OnlyKillsFrozen) && cull.PreventsKill(m, ProjectileWorldTime(player)))
            cull = cull with { CannotKill = true };
        // The culling context is the attack's cached offensive snapshot and is passed for every victim of an area
        // skill. `player` is Rampage's freshness-scoped source: only the first target gets a rebuilt snapshot, so it
        // must stay separate from the stats the cull reads.
        var cullStats = cullPlayer ?? playerStats;
        int threshold = m.Rarity is MonsterRarity.Normal or MonsterRarity.Magic
            ? Math.Max(cull.Threshold, cull.NormalMagicThreshold) : cull.Threshold;
        if (cull.AgainstBleedingWithWeapon && m.Bleeds.IgnitedAt(ProjectileWorldTime(player)))
            threshold = Math.Max(10, threshold);
        // Conditional culling sources that depend on the target's state grant the standard 10% cull.
        // Pacifism (CannotKill) still governs the hit.
        if (threshold < 10 && !cull.CannotKill && cullStats is not null && !cull.SkipConditionalCull)
        {
            int Get(uint k) => cullStats.GetValueOrDefault(k);
            bool applies = false;
            double now = ProjectileWorldTime(player);
            if (Get(Stat.CullingStrikeOnBurningEnemies) != 0 && BurningTarget(player, m, now)) applies = true;
            if (Get(Stat.CullingStrikeOnFrozenEnemies) != 0
                && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0) applies = true;
            if (Get(Stat.CullingStrikeVsCursedEnemies) != 0 && m.HasCurses && m.Curses.HasActive(now)) applies = true;
            if (m.HasCurses)
            {
                bool marked = Get(Stat.CullingStrikeVsMarkedEnemy) != 0;
                bool poacher = Get(Stat.CullingStrikeOnEnemiesAffectedByPoachersMark) != 0;
                if (marked || poacher)
                    foreach (var curse in m.Curses.All.Values)
                        if (curse.Mark && curse.IsActiveAt(now) && (marked || curse.Effect == "PoachersMark"))
                        {
                            applies = true;
                            break;
                        }
            }
            if (Get(Stat.CulledIfHitWhileUnder10PctLife) != 0 && m.Life * 100L <= m.MaxLife * 10L) applies = true;
            if (applies) threshold = 10;
        }
        if (cull.CannotKill)
        {
            // Pacifism: the hit cannot kill, so it leaves one Life and the cull below has nothing left to take.
            damage = (int)Math.Min(damage, Math.Max(0, (long)m.Life - 1));
            threshold = 0;
        }
        uint beforeHit = m.Life;
        var hitOrder = HitOrder(player, player.Id);
        var lifeOrder = new WorldOrder(hitOrder.Key, hitOrder.Life);
        bool shatter = cull.ShatterFrozen && !cull.CannotKill && m.Rarity != MonsterRarity.Unique
            && beforeHit * 3L < m.MaxLife
            && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, ProjectileWorldTime(player)) > 0;
        (uint Life, bool StageStarts) TakeHitDamage(int amount)
        {
            using var _ = new FloorDamageScope(
                cull.Proxy ? FloorDamageSource.Proxy(player) : FloorDamageSource.Direct(player));
            return TakeOwnerDamageLocked(player, m, amount, rampageSource, playerStats, deferLifeLoss: true);
        }
        var hit = TakeHitDamage(damage);
        // Glacial Hammer's shatter has its own condition and leaves no overkill damage or cull recovery. Neither it nor the
        // cull below hits an immune monster again (a Final Gasp ghost this hit just started): the second hit could take
        // nothing, and would end the window's start before the caller names a minion or totem as the killer.
        if (shatter && hit.Life > 0 && !hit.StageStarts && !m.StageRunning && !m.Invulnerable
            && !m.NonTargetable && !m.EntranceGrace && !m.ScriptHeld)
        {
            m.Overkill = 0;
            if (hit.Life < m.Life && m.ObjectId != 0)
                player.Frames.Area?.Life.LosingLife(m, InstanceProtocol.LifeReasonHit, lifeOrder);
            m.Life = hit.Life;
            hit = TakeHitDamage((int)Math.Min(int.MaxValue, hit.Life));
            return Complete(hit);
        }
        // The direct hit's excess feeds overkill effects; a subsequent cull contributes no overkill.
        m.Overkill = beforeHit > 0 && hit.Life == 0
            ? (int)Math.Clamp((long)damage - beforeHit, 0, int.MaxValue) : 0;
        if (threshold <= 0 || hit.Life == 0 || hit.StageStarts || m.StageRunning || m.Invulnerable
            || m.NonTargetable || m.EntranceGrace || m.ScriptHeld) return Complete(hit);
        long cullLife = m.MaxLife * (long)threshold / 100;
        if (Quantities.HasOverrides)
            cullLife = (long)Math.Clamp(Quantities.Of("culling_strike_life_threshold", cullLife,
                CullingStrikeThresholdInputs, [m.MaxLife, threshold], LeagueFor(player)), 0, m.MaxLife);
        if (hit.Life > cullLife || m.Mods.Effects[Stat.ImmuneToCullingStrike] != 0) return Complete(hit);
        if (hit.Life < m.Life && m.ObjectId != 0)
            player.Frames.Area?.Life.LosingLife(m, InstanceProtocol.LifeReasonHit, lifeOrder);
        m.Life = hit.Life;
        hit = TakeHitDamage((int)Math.Min(int.MaxValue, hit.Life));

        if (hit.Life == 0 && m.Hostile)
        {
            if (cullStats is not null) player.RecentEvents.Record(StatConditions.Culled, AreaTime(player));
            if (!cull.Proxy && player.PlayerLife > 0 && cullStats?.GetValueOrDefault(Stat.FrenzyAndPowerChargeAddDurationMsOnCull) is > 0 and var addedMs)
            {
                var charges = ChargesOf(player);
                double now = AreaTime(player);
                bool changed;
                lock (charges.StateGate)
                {
                    double seconds = addedMs / 1000d;
                    changed = !charges.Converted(ChargeType.Frenzy)
                        && charges.State.Extend(ChargeType.Frenzy, now, seconds);
                    changed |= !charges.Converted(ChargeType.Power)
                        && charges.State.Extend(ChargeType.Power, now, seconds);
                }
                if (changed) ProjectilesFor(player).PresentCharges();
            }
            if (!cull.Proxy && player.PlayerLife > 0 && cull.GrantPowerChargeOnCull)
                ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Power, 1, "Vaal Power Siphon cull"));
        }
        bool cannotRecoverLife = hit.Life == 0 && cullStats is not null && CullBlocksLifeRecovery(cullStats);
        if (hit.Life == 0 && m.Hostile && cull.MinionRecipient is { } fighter
            && fighter.Monster.Effects[Stat.OnslaughtBuffDurationOnCullingStrikeMs] is > 0 and var fighterOnslaughtMs)
            GainMinionOnslaughtLocked(player, fighter, AreaTime(player), fighterOnslaughtMs / 1000d);

        if (hit.Life == 0 && cull.RecoverLifePct > 0 && cull.MinionRecipient is { } minion)
            RecoverMinionLifeLocked(player, minion, (long)minion.Monster.MaxLife * cull.RecoverLifePct / 100);
        else if (!cannotRecoverLife && hit.Life == 0 && cull.RecoverLifePct > 0 && player.PlayerLife > 0)
        {
            // Instant recovery, sent with the next vitals update like instant leech.
            var leech = LeechOf(player);
            uint before = player.PlayerLife;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, player.PlayerMaxLife * cull.RecoverLifePct / 100d,
                ref leech.LifeInstantCarry, minimum: 1);
            leech.InstantLifeChanged |= before != player.PlayerLife;
        }
        if (hit.Life == 0 && cullStats is not null)
        {
            int Get(uint k) => cullStats.GetValueOrDefault(k);
            int lifeGained = Get(Stat.LifeGainedOnCull);
            int manaGained = Get(Stat.ManaGainedOnCull);
            if (m.Hostile && player.PlayerLife > 0
                && Get(Stat.OnslaughtBuffDurationOnCullingStrikeMs) is > 0 and var onslaughtMs
                && KillOnslaughtOf(player).Gain(AreaTime(player), onslaughtMs / 1000d))
                Marked(player, PlayerStatStep.Onslaught);
            if (!cannotRecoverLife && lifeGained > 0 && player.PlayerLife > 0)
            {
                // The same capped recovery the other instant Life sources use: reserved Life and Petrified Blood apply.
                var leech = LeechOf(player);
                uint before = player.PlayerLife;
                player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, lifeGained,
                    ref leech.LifeInstantCarry, minimum: 1);
                leech.InstantLifeChanged |= before != player.PlayerLife;
            }
            if (manaGained > 0 && !ManaRecoveryBlocked(player, ProjectileWorldTime(player)))
            {
                // Carry and client update follow the same rule as recovery on kill, including a gain up to full Mana.
                var leech = LeechOf(player);
                uint before = player.PlayerMana;
                player.PlayerMana = RecoveryPool.Advance(before, (uint)UnreservedMana(player), manaGained,
                    ref leech.ManaInstantCarry);
                leech.InstantManaChanged |= before != player.PlayerMana;
            }
        }
        return Complete(hit, culled: hit.Life == 0);

        (uint Life, bool StageStarts) Complete((uint Life, bool StageStarts) result, bool culled = false)
        {
            if (result.Life > 0 && result.Life < beforeHit && (m.Effects.GainFrenzyChargePerQuarterLifeValue > 0
                    || m.Effects.GainPowerChargePerQuarterLifeValue > 0))
                GainChargesFromQuarterLifeLostLocked(player.Area, m, beforeHit, result.Life,
                    ProjectileWorldTime(player));
            if (result.Life < m.Life && m.ObjectId != 0)
                player.Frames.Area?.Life.LosingLife(m, culled ? InstanceProtocol.LifeReasonCull : InstanceProtocol.LifeReasonHit,
                    lifeOrder);
            return result;
        }
    }

    static bool CullBlocksLifeRecovery(IReadOnlyDictionary<uint, int> stats) =>
        LifeRecovery.NonLeechBlocked(key => stats.GetValueOrDefault(key));

    // Burning covers the supported non-ignite sources too. Righteous Fire only puts its aura on the monsters in range
    // and ticks their burn; the DoT itself never reaches this hit path, so it cannot cull on its own. `m.Burn` is only
    // the DoT's fractional carry and is never cleared, so it is not a burning signal.
    static bool BurningTarget(Player player, SpawnedMonster m, double? at = null) =>
        BurningAt(m, at ?? ProjectileWorldTime(player), player);

    static bool BurningAt(SpawnedMonster m, double now, Player? player)
    {
        if (m.Ignites.IgnitedAt(now) || m.HeraldBurns.IgnitedAt(now) || TrarthusBurning(m, now)
            || ConflagrationBurning(m, now) || BloodSpellBurning(m, now) || RunningCinderflame(m, now) > 0)
            return true;
        if (player is null) return false;
        if (ProjectileSession.OnBurningDamageGround(player.Area, m, now)
            || InfernalLegionFields.TryGetValue(player, out var field) && field.Burning.Contains(m)) return true;
        foreach (var other in player.Instance?.Presence.PlayersExcept(player.Id) ?? [])
            if (other.PlayerLife > 0 && other.Instance == player.Instance
                && InfernalLegionFields.TryGetValue(other, out var otherField) && otherField.Burning.Contains(m)) return true;
        return DamageAuraBurning(player.Area, m, now);
    }
}

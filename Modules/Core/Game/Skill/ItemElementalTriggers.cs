using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using HitSkill = (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem);

public static partial class Game
{
    /// <summary>The stun of a hit an item's skill makes: the owner's stun rules for that skill, with the weapon's
    /// local threshold reduction and weapon family passed in. No owner is set, so the player gains nothing from the
    /// stun (life, charges, rage, fortification); chill and bleed aggravation still apply. Call before the hit is applied.</summary>
    static StunHit ItemSkillStun(Player player, SupportedGem gem, SpawnedMonster m, int damage, DamagePacket resisted,
        bool attack, bool critical, IReadOnlyDictionary<uint, int> playerStats, DamagePacket? taken = null,
        IReadOnlyDictionary<uint, int>? local = null, string? weaponClass = null) =>
        OwnerStun(player, gem.Effect, m, StunDamage(player, m, damage), resisted, melee: false, spell: !attack, critical, playerStats, gem.Stats,
            localStunReduction: local?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct) ?? 0,
            weaponClass: weaponClass, takenOverride: taken).WithoutOwner();

    // Direct item hits skip the regular skill contact pipeline. Keep one crit result for damage and on-hit effects.
    static MonsterHit? ApplyItemHitLocked(Player player, uint id, SpawnedMonster target, double now,
        IReadOnlyDictionary<uint, int> stats, SupportedGem gem, bool attack, int chance, int multiplier,
        SkillCriticalRoll criticalRoll, HitRollModifiers rolls, DamagePacket packet, HitResistances.Mods mods,
        Penetration.PerType penetration, Random random, out int damage, out bool critical, out DamagePacket resisted,
        out int appliedMultiplier, out HitTakenRules takenRules, LeechSources? leech = null, bool canCull = false,
        int blockedPct = 0, int? confirmChance = null, ImpaleRules? impale = null, ImpaleRules? criticalImpale = null,
        bool ailmentsFollow = false, Func<Cull, int, DamagePacket, bool, Cull>? beforeHit = null)
    {
        bool twice = false;
        critical = CanCritTarget(target, stats, now)
            && RollCriticalStrike(player, CriticalChanceOn(player, id, chance, null), out twice,
                gem.Stats, attack, criticalRoll, stats)
            && (confirmChance is null || EvasionEntropy.ConfirmsCritical(confirmChance.Value, player.AttackAccuracyRandom));
        var rolled = HitRollModifiers.ApplyStrikeDamage(rolls.RollBeforeDamageMultiplier(packet, random), critical, stats);
        rolled = GameEvents.WithOutgoingDamage(player, stats, target, rolled);
        (damage, _, resisted, takenRules) = ResolveMonsterHit(target, rolled, critical, attack, now, mods,
            PenetrationAgainst(player, id, now, penetration), rolls.InvertsResistance(random), random,
            cannotSuppress: TargetStateModifiers.CannotSuppressSpell(target, now, player.Id, stats, gem.Stats));
        appliedMultiplier = critical ? BifurcatedCriticalMultiplier(
            CriticalMultiplierOn(target, multiplier, now, stats, gem.Stats, player), twice) : 100;
        if (critical) damage = DamageModel.CriticalDamage(damage, appliedMultiplier);
        int chaos = MonsterHitChaosDamage(target, resisted, !attack, now, damage, takenRules);
        var cull = canCull ? Cull.Of(stats, gem.Stats, critical, spell: !attack)
            : new Cull(0, 0, CannotKill: stats.GetValueOrDefault(Stat.HitsCannotKillEnemies) != 0)
            { OnlyKillsFrozen = stats.GetValueOrDefault(Stat.HitsCanOnlyKillFrozenEnemies) > 0 };
        if (blockedPct > 0)
        {
            ApplyMonsterBlockedDamageLocked(player, target, blockedPct, damage, chaos, now,
                cannotKill: cull.CannotKill, skillStats: gem.Stats);
            return null;
        }
        if ((critical ? criticalImpale : impale) is { } rules)
            damage = WithImpaleHitLocked(player, target, damage, rolled, critical, appliedMultiplier, rules).Damage;
        var amount = damage;
        var components = resisted;
        var taken = takenRules;
        var crit = critical;
        double arctic = MonsterArcticArmourFactor(target, ProjectileWorldTime(player));
        // Given the cull, the damage, its parts by type and the critical result before life changes; returns the cull.
        if (beforeHit is not null) cull = beforeHit(cull, damage, resisted, critical);
        void LeechFromHit() => LeechOnHitTargetLocked(player, target,
            MonsterArcticPacket(MonsterTakenComponents(target, components, !attack, now, taken), arctic),
            MonsterArcticInt(amount, arctic), leech!, id, crit);
        var hit = ApplyTypedMonsterHitLocked(player, target, damage, chaos, playerStats: stats,
            cull: cull, critical: critical, breakdown: resisted, onAccepted: leech is null || damage <= 0 ? null : LeechFromHit);
        if (hit is { Life: > 0 })
            CoverInAshOnHitLocked(target, ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.CoverInAshOnHitPct)
                + gem.Stats.GetValueOrDefault(Stat.CoverInAshOnHitPct) + BurningAshChance(player, stats, now)), now, random);
        // Before the caller's ignite or poison reaches the corpse. ailmentsFollow: the caller runs AilmentsOnHitLocked,
        // which decides it once the hit's own freeze is on.
        if (hit is { Life: 0, StageStarts: false } && !ailmentsFollow)
            KilledByOwnHitLocked(player, id, target, stats, gem.Stats, now, random, gem.Effect);
        return hit;
    }

    public const string TriggeredExplosionEffect = "TriggeredExplosion";
    public const string FireBurstOnHitEffect = "FireBurstOnHit";
    public const string IgnitionBlastEffect = "IgnitionBlast";
    public const string BoneNovaEffect = "BoneNova";
    public const string IcicleBurstEffect = "IcicleBurst";
    public const string LightningBoltEffect = "LightningBolt";
    public const string LightningBoltOnHitEffect = "LightningBoltOnHit";
    public const string TriggeredShockedGroundEffect = "TriggeredShockedGround";
    public const string TriggeredShockedGroundOnHitEffect = "TriggeredShockedGroundOnHit";
    public const string ResentmentCindersEffect = "ResentmentUniqueSkill";
    public const string AnimosityTearsEffect = "AnimosityUniqueSkill";
    public const string SolartwineBlindingNovaEffect = "SolartwineBlindingNova";
    public const string BitingBraidNovaEffect = "BitingBraidNova";

    public static bool IsItemElementalTriggerEffect(string? effectId) =>
        effectId is TriggeredExplosionEffect or FireBurstOnHitEffect or IgnitionBlastEffect
            or BoneNovaEffect or IcicleBurstEffect or LightningBoltEffect or LightningBoltOnHitEffect
            or TriggeredShockedGroundEffect or TriggeredShockedGroundOnHitEffect
            or ResentmentCindersEffect or AnimosityTearsEffect
            or SolartwineBlindingNovaEffect or BitingBraidNovaEffect;

    const ushort CinderflameBuffRow = 239;
    const int CinderflameLimit = 10;
    const int CinderflameForExposure = 5;
    const ushort WeepingBlackBuffRow = 240;
    const int WeepingBlackLimit = 5;

    sealed class BowDotStack(double until)
    {
        public readonly double Until = until;
        public double Carry;
        public AreaTimer? Timer;
    }

    sealed class ItemBowDotState
    {
        public readonly List<BowDotStack> Fire = [];
        public readonly List<BowDotStack> Physical = [];
    }

    static readonly RuleTable<SpawnedMonster, ItemBowDotState> ItemBowDots = new();

    /// <summary>Number of active Cinders / Tears of Rot DoT effects on <paramref name="monster"/>.</summary>
    public static int ActiveItemBowDotCount(SpawnedMonster monster, double now) =>
        ItemBowDots.TryGetValue(monster, out var state)
            ? state.Fire.Count(stack => stack.Until > now) + state.Physical.Count(stack => stack.Until > now)
            : 0;

    /// <summary>The Flame of Hope: "Inflict Fire Exposure on Hit against Enemies with 5 Cinderflame, applying -25% to Fire
    /// Resistance": <paramref name="magnitude"/> against a monster that has them, else 0. The stat is named after the
    /// maximum, but Cinders stacks to ten and the line says 5.</summary>
    static int CinderflameExposure(SpawnedMonster monster, int magnitude, double now) =>
        magnitude < 0 && RunningCinderflame(monster, now) >= CinderflameForExposure ? magnitude : 0;

    static int RunningCinderflame(SpawnedMonster monster, double now)
    {
        if (!ItemBowDots.TryGetValue(monster, out var state)) return 0;
        int running = 0;
        foreach (var stack in state.Fire)
            if (stack.Until > now) running++;
        return running;
    }

    sealed class ItemShockedGroundPatch
    {
        public required ulong SourceId;
        public required (int X, int Y) Centre;
        public required int Radius;
        public required double EndsAt;
        public required int BaseShockPct;
        public required int Epoch;
        public required IReadOnlyDictionary<uint, int> PlayerStats;
        public HashSet<SpawnedMonster> Contacts = [];
        public HashSet<SpawnedMonster> Scratch = [];

        public void Clear(SpawnedMonster monster, double now) =>
            monster.Ailments.RemoveAura(MonsterElementalAilments.Kind.Shock, SourceId, now);

        public void ClearContacts(double now)
        {
            foreach (var monster in Contacts) Clear(monster, now);
            Contacts.Clear();
            Scratch.Clear();
        }
        public IReadOnlyDictionary<uint, int>? SkillStats;
    }

    static readonly RuleTable<Player, List<ItemShockedGroundPatch>> ItemShockedGrounds = new();
    static long NextItemShockedGroundId = 0x7100_0000;

    /// <summary>Number of active item-triggered Shocked Ground patches belonging to <paramref name="player"/>.</summary>
    public static int ActiveItemShockedGroundCount(Player player, double now)
    {
        if (!ItemShockedGrounds.TryGetValue(player, out var patches)) return 0;
        int count = 0;
        for (int i = 0; i < patches.Count; i++)
            if (now < patches[i].EndsAt) count++;
        return count;
    }

    internal static void ClearItemShockedGrounds(Player player)
    {
        if (!ItemShockedGrounds.TryGetValue(player, out var patches)) return;
        double now = AreaTime(player);
        foreach (var patch in patches) patch.ClearContacts(now);
        patches.Clear();
        ItemShockedGrounds.Remove(player);
    }

    internal static void ClearAllItemShockedGrounds()
    {
        foreach (var (player, _) in ItemShockedGrounds) ClearItemShockedGrounds(player);
    }

    [Flags]
    enum WornElementalTriggerMask : byte
    {
        None = 0,
        OnHitAny = 1,
        OnHitAttack = 2,
        OnHitFrozen = 4,
        OnHitCrit = 8,
        OnHitMeleeCrit = 16,
        WhenHit = 32,
        OnKill = 64,
    }

    sealed record WornElementalTriggerCache(IReadOnlyList<WornGrantedSkills.Grant> Grants, long ModRevision, WornElementalTriggerMask Mask);

    static readonly RuleTable<Player, WornElementalTriggerCache> WornElementalTriggerCaches = new();

    static WornElementalTriggerMask WornElementalMaskOf(Player player)
    {
        var worn = AllWornGrantedSkillsOf(player);
        long modRev = ItemsFor(player).Mods.Revision;
        if (WornElementalTriggerCaches.TryGetValue(player, out var cache)
            && ReferenceEquals(cache.Grants, worn) && cache.ModRevision == modRev)
            return cache.Mask;
        WornElementalTriggerMask mask = WornElementalTriggerMask.None;
        for (int i = 0; i < worn.Count; i++)
        {
            switch (worn[i].EffectId)
            {
                case FireBurstOnHitEffect:
                case TriggeredShockedGroundOnHitEffect:
                    mask |= WornElementalTriggerMask.OnHitAny;
                    break;
                case BoneNovaEffect:
                case ResentmentCindersEffect:
                case AnimosityTearsEffect:
                    mask |= WornElementalTriggerMask.OnHitAttack;
                    break;
                case IcicleBurstEffect:
                    mask |= WornElementalTriggerMask.OnHitFrozen;
                    break;
                case LightningBoltEffect:
                    mask |= WornElementalTriggerMask.OnHitCrit;
                    break;
                case TriggeredStarfallEffect:
                    mask |= WornElementalTriggerMask.OnHitMeleeCrit;
                    break;
                case TriggeredShockedGroundEffect:
                case SolartwineBlindingNovaEffect:
                case BitingBraidNovaEffect:
                    mask |= WornElementalTriggerMask.WhenHit;
                    break;
                case TriggeredExplosionEffect:
                case IgnitionBlastEffect:
                    mask |= WornElementalTriggerMask.OnKill;
                    break;
            }
        }
        WornElementalTriggerCaches.AddOrUpdate(player, new WornElementalTriggerCache(worn, modRev, mask));
        return mask;
    }

    internal static bool ItemElementalOnHitPossible(Player player) =>
        (WornElementalMaskOf(player) & (WornElementalTriggerMask.OnHitAny | WornElementalTriggerMask.OnHitAttack
            | WornElementalTriggerMask.OnHitFrozen | WornElementalTriggerMask.OnHitCrit | WornElementalTriggerMask.OnHitMeleeCrit)) != 0;

    static bool HasWornItemElementalOnHit(Player player, bool attack = true, bool critical = true,
        bool frozen = true, bool melee = true)
    {
        var mask = WornElementalMaskOf(player);
        if (mask == WornElementalTriggerMask.None) return false;
        if ((mask & WornElementalTriggerMask.OnHitAny) != 0) return true;
        if (attack && (mask & WornElementalTriggerMask.OnHitAttack) != 0) return true;
        if (frozen && (mask & WornElementalTriggerMask.OnHitFrozen) != 0) return true;
        if (critical && (mask & WornElementalTriggerMask.OnHitCrit) != 0) return true;
        if (attack && melee && critical && (mask & WornElementalTriggerMask.OnHitMeleeCrit) != 0) return true;
        return false;
    }

    static bool HasWornItemElementalWhenHit(Player player) =>
        (WornElementalMaskOf(player) & WornElementalTriggerMask.WhenHit) != 0;

    static bool HasWornItemElementalOnKill(Player player) =>
        (WornElementalMaskOf(player) & WornElementalTriggerMask.OnKill) != 0;

    // Filter the actual skill list once, preserving its order (including duplicate item grants).
    // Its array belongs to either the published skill set or this stat scope.
    static readonly RuleTable<HitSkill[], (HitSkill Skill, string Effect)[]> ElementalHitSkills = new();

    static (HitSkill Skill, string Effect)[] ElementalHitSkillsOf(Player player)
    {
        var gems = CurrentActiveSkills(player)?.Gems ?? GemSkillEffects(player);
        if (gems is HitSkill[] array && ElementalHitSkills.TryGetValue(array, out var cached)) return cached;
        var skills = SkillsFor(player);
        List<(HitSkill, string)>? matches = null;
        foreach (var gem in gems)
        {
            string? effect = skills.EffectId(gem.Effect);
            if (effect is FireBurstOnHitEffect or BoneNovaEffect or IcicleBurstEffect or LightningBoltEffect
                or TriggeredShockedGroundOnHitEffect or TriggeredStarfallEffect or ResentmentCindersEffect or AnimosityTearsEffect)
                (matches ??= []).Add((gem, effect));
        }
        var result = matches?.ToArray() ?? [];
        if (gems is HitSkill[] key) ElementalHitSkills.AddOrUpdate(key, result);
        return result;
    }

    // A fractional chance consumes RNG *before* cooldown admission, but only for an enabled
    // skill. Only a guaranteed trigger can skip that validation and roll while recovering.
    static bool ItemHitCoolingDown(Player player, ushort id, SupportedGem gem, double now)
    {
        if (!player.SingleUseCooldowns.TryGetValue(CooldownKey(player, gem.Effect, gem.Level), out var state)
            || state.Ready) return false;
        var stats = CharacterPlayerStats(player);
        if (IgnoresCooldown(player, gem.Effect, stats, gem.Stats, triggered: true)) return false;
        var plan = CurrentActiveSkills(player) is { } active
            ? active.SkillGraphOf(player, id, gem).Cooldown : CooldownPlan(player, gem, stats);
        if (plan is not { } cooldown || cooldown.Uses != state.Uses || cooldown.RecoveryRate != state.Rate) return false;
        state.Refresh(now, state.Rate);
        return !state.Ready;
    }

    // S-419 (FireBurstOnHit), S-421 (BoneNova), S-422 (IcicleBurst), S-423 (LightningBolt on crit),
    // S-424 (TriggeredShockedGroundOnHit).
    internal static int TriggerItemElementalOnHitLocked(Player player, SpawnedMonster target, bool attack,
        bool critical, double now, bool targetFrozen, bool melee = false, bool impaledBeforeBowHit = false,
        (bool Bleeding, bool Frozen)? ailmentsBeforeHit = null)
    {
        if (!target.Hostile || target.Invulnerable || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;

        targetFrozen = ailmentsBeforeHit?.Frozen ?? targetFrozen;
        if (!HasWornItemElementalOnHit(player, attack, critical, targetFrozen, melee)) return 0;
        bool targetBleeding = ailmentsBeforeHit?.Bleeding ?? (target.Bleeds.Burning || target.Bleeds.IgnitedAt(now));
        int triggered = 0;
        var hitAt = target.Walk.Position(now);
        foreach (var (source, effectId) in ElementalHitSkillsOf(player))
        {
            if (effectId is ResentmentCindersEffect or AnimosityTearsEffect)
            {
                if (!attack || WeaponFor(player).ItemClass != "Bow") continue;
                if (effectId == AnimosityTearsEffect && (!impaledBeforeBowHit || target.Dead || target.Life == 0)) continue;
                var bow = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, bow.Effect, source.Id, triggered: true) is null
                    && ExecuteItemBowDotLocked(player, source.Id, bow, effectId, target, now))
                    triggered++;
                continue;
            }
            uint? chanceStat = effectId switch
            {
                FireBurstOnHitEffect or TriggeredShockedGroundOnHitEffect => Stat.CastOnHitPct,
                BoneNovaEffect when attack && targetBleeding => Stat.AttackTriggerOnHittingBleedingEnemyPct,
                IcicleBurstEffect when targetFrozen => Stat.TriggerOnHitVsFrozenEnemyPct,
                LightningBoltEffect when critical => Stat.CastOnCritPct,
                TriggeredStarfallEffect when attack && melee && critical => Stat.AttackTriggerOnMeleeCriticalHitPct,
                _ => null,
            };
            if (chanceStat is not uint key) continue;
            var basis = BaseSupportedSkill(player, source.Id);
            int chance = basis.Stats.GetValueOrDefault(key, effectId == TriggeredStarfallEffect ? 100 : 0);
            if (chance <= 0 || chance >= 100 && ItemHitCoolingDown(player, source.Id, basis, now)) continue;
            if (GemSkillInstanceDisabled(player, basis.Effect, source.Id, triggered: true) is not null
                || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
            var gem = ProjectSupportedSkill(player, source.Id, basis);
            bool fired = effectId switch
            {
                FireBurstOnHitEffect or LightningBoltEffect => ExecuteItemSpellBurstLocked(player, source.Id, gem,
                    effectId, hitAt, now, extraFireFlat: 0, baseRadius: effectId == FireBurstOnHitEffect ? 22 : 18),
                BoneNovaEffect or IcicleBurstEffect => ExecuteItemAttackNovaLocked(player, source.Id, gem,
                    effectId, target.ObjectId, hitAt, now),
                TriggeredShockedGroundOnHitEffect => SpawnItemShockedGroundLocked(player, source.Id, gem, effectId, hitAt, now),
                TriggeredStarfallEffect => ExecuteTriggeredStarfallLocked(player, source, gem, hitAt, now),
                _ => false,
            };
            if (fired) triggered++;
        }
        return triggered;
    }

    // S-424 (TriggeredShockedGround) & S-440 (Blazing Glare / Caustic Retribution when hit).
    internal static int TriggerItemElementalWhenHitLocked(Player player, double now, uint attacker)
    {
        if (attacker == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !HasWornItemElementalWhenHit(player))
            return 0;

        var skills = SkillsFor(player);
        int triggered = 0;
        var centre = player.Walk.Position(now);
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId) continue;
            if (effectId == TriggeredShockedGroundEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.CastWhenHitPct);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) continue;
                if (SpawnItemShockedGroundLocked(player, source.Id, gem, TriggeredShockedGroundEffect, centre, now))
                    triggered++;
            }
            else if (effectId is SolartwineBlindingNovaEffect or BitingBraidNovaEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.CastWhenHitPct, 100);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) continue;
                int level = Math.Max(1, player.Pools.Level);
                if (effectId == SolartwineBlindingNovaEffect)
                {
                    int minF = gem.Stats.GetValueOrDefault(Stat.MinimumAddedFireDamagePerLevel, 15) * level;
                    int maxF = gem.Stats.GetValueOrDefault(Stat.MaximumAddedFireDamagePerLevel, 26) * level;
                    if (ExecuteItemSpellBurstLocked(player, source.Id, gem, effectId, centre, now,
                            extraFireFlat: 0, baseRadius: 30, extraFireMin: minF, extraFireMax: maxF, blindOnHit: true))
                        triggered++;
                }
                else
                {
                    int minC = gem.Stats.GetValueOrDefault(Stat.MinimumAddedChaosDamagePerLevel, 11) * level;
                    int maxC = gem.Stats.GetValueOrDefault(Stat.MaximumAddedChaosDamagePerLevel, 19) * level;
                    if (ExecuteItemSpellBurstLocked(player, source.Id, gem, effectId, centre, now,
                            extraFireFlat: 0, baseRadius: 30, extraChaosMin: minC, extraChaosMax: maxC))
                        triggered++;
                }
            }
        }
        return triggered;
    }

    // S-416 (TriggeredExplosion: Fire Burst on kill) & S-420 (IgnitionBlast: ignited enemy death explosion).
    internal static void QueueItemElementalOnKillLocked(Player player, SpawnedMonster victim, (int X, int Y) at)
    {
        if (!victim.Hostile || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !HasWornItemElementalOnKill(player))
            return;

        double killedAt = AreaTime(player);
        bool victimIgnited = victim.Ignites.Burning || victim.Ignites.DiedBurning || victim.Ignites.IgnitedAt(killedAt);
        long victimMaxLife = Math.Max(0, victim.MaxLife);

        var skills = SkillsFor(player);
        List<(ushort Id, int Effect, string EffectId)>? matches = null;
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId) continue;
            if (effectId != TriggeredExplosionEffect && (effectId != IgnitionBlastEffect || !victimIgnited))
                continue;
            (matches ??= []).Add((source.Id, source.Effect, effectId));
        }
        if (matches is null) return;

        int epoch = player.ProjectileEpoch;
        var lifetime = CombatLifetime;
        player.Area.Defer(_ =>
        {
            if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !player.ProjectileActive(epoch)
                || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0 || InTown(player))
                return;
            double now = AreaTime(player);
            foreach (var (id, effect, effectId) in matches)
            {
                var gem = SupportedSkill(player, id);
                if (gem.Effect != effect || GemSkillInstanceDisabled(player, gem.Effect, id, triggered: true) is not null)
                    continue;
                if (effectId == TriggeredExplosionEffect)
                {
                    int chance = gem.Stats.GetValueOrDefault(Stat.ChanceToCastOnKillPctTargetSelf, 100);
                    if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
                    ExecuteItemSpellBurstLocked(player, id, gem, effectId, at, now, extraFireFlat: 0, baseRadius: 20);
                }
                else if (effectId == IgnitionBlastEffect)
                {
                    int lifePct = gem.Stats.GetValueOrDefault(Stat.IgnitionBlastPctMaxLifeAsFireOnDeath);
                    int extraFire = lifePct > 0
                        ? (int)Math.Clamp(victimMaxLife * lifePct / 100L, 0L, int.MaxValue) : 0;
                    ExecuteItemSpellBurstLocked(player, id, gem, effectId, at, now, extraFireFlat: extraFire, baseRadius: 22);
                }
            }
        });
    }

    sealed class ItemTriggerCooldownLedger
    {
        public GameArea? Area;
        public readonly System.Collections.Concurrent.ConcurrentDictionary<int, (GameArea Area, double ReadyAt, SingleUseCooldownState State, int UseVersion, int ResetVersion)> Entries = new();
    }

    static readonly RuleTable<Player, ItemTriggerCooldownLedger> ItemTriggerLastAdmitted = new();

    static bool TryItemTriggerCooldown(Player player, ushort skillId, SupportedGem gem, double now)
    {
        if (CooldownForSkill(player, skillId) is not { } cooldown) return true;
        int cooldownKey = CooldownKey(player, gem.Effect, skillId);
        double effectiveSeconds = cooldown.EffectiveSeconds();
        // On lockstep clients the client ticks local cooldowns on discrete ~33 ms frames, so a triggered 0x01ce
        // emitted right at EffectiveSeconds() can fail Action::CanExecute until the next frame completes.
        bool enforceLockstepMargin = player.Connection.LockstepClient && cooldown.Uses == 1
            && double.IsFinite(effectiveSeconds) && effectiveSeconds > 0;
        var area = player.Area;
        if (ItemTriggerLastAdmitted.TryGetValue(player, out var ledger))
        {
            if (!ReferenceEquals(Volatile.Read(ref ledger.Area), area))
            {
                lock (ledger)
                {
                    if (!ReferenceEquals(ledger.Area, area))
                    {
                        foreach (var entry in ledger.Entries)
                            if (!ReferenceEquals(entry.Value.Area, area))
                                ledger.Entries.TryRemove(entry.Key, out _);
                        Volatile.Write(ref ledger.Area, area);
                    }
                }
            }
            if (player.Connection.LockstepClient && cooldown.Uses == 1 && ledger.Entries.TryGetValue(cooldownKey, out var last))
            {
                var currentState = SingleUseState(player, gem.Effect, skillId);
                if (!ReferenceEquals(last.Area, area)
                    || currentState is null
                    || !ReferenceEquals(currentState, last.State)
                    || currentState.UseVersion != last.UseVersion
                    || currentState.ResetVersion != last.ResetVersion)
                    ledger.Entries.TryRemove(cooldownKey, out _);
                else if (currentState.FullyRecovered)
                {
                    double margin = FrameMs / 1000.0 - 1e-3;
                    double recoveredDeadline = currentState.RecoveredAt is double recAt && double.IsFinite(recAt)
                        ? recAt + margin
                        : last.ReadyAt;
                    if (now < recoveredDeadline) return false;
                    ledger.Entries.TryRemove(cooldownKey, out _);
                }
                else
                {
                    double liveRate = currentState.PreviewRecoveryRate(cooldown.RecoveryRate);
                    bool stateRateValid = double.IsFinite(currentState.Rate) && currentState.Rate > 0;
                    bool liveRateValid = double.IsFinite(liveRate) && liveRate > 0;
                    if (!double.IsFinite(currentState.RemainingSeconds) || !double.IsFinite(currentState.ReadyAt)
                        || !stateRateValid || !liveRateValid)
                    {
                        if (!stateRateValid && liveRateValid && !currentState.RecoveryFrozen)
                        {
                            currentState.RefreshForPlan(now, cooldown.RecoveryRate);
                            double margin = FrameMs / 1000.0 - 1e-3;
                            if (currentState.FullyRecovered)
                            {
                                double recoveredDeadline = currentState.RecoveredAt is double recAt && double.IsFinite(recAt)
                                    ? recAt + margin
                                    : last.ReadyAt;
                                if (now < recoveredDeadline) return false;
                                ledger.Entries.TryRemove(cooldownKey, out _);
                            }
                            else if (!double.IsFinite(currentState.ReadyAt) || now < currentState.ReadyAt + margin)
                                return false;
                        }
                        else if (currentState.RecoveryFrozen) return false;
                        else
                        {
                            double margin = FrameMs / 1000.0 - 1e-3;
                            double deadline = stateRateValid && double.IsFinite(currentState.ReadyAt)
                                ? currentState.ReadyAt + margin
                                : last.ReadyAt;
                            if (now < deadline) return false;
                        }
                    }
                    else
                    {
                        double trueReadyAt = currentState.ReadyAt <= now
                            ? currentState.ReadyAt
                            : now + (currentState.ReadyAt - now) * currentState.Rate / liveRate;
                        if (!double.IsFinite(trueReadyAt) || now < trueReadyAt + FrameMs / 1000.0 - 1e-3)
                            return false;
                    }
                }
            }
        }
        if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                cooldownAt: now) || ticket?.TryExecute(player, gem.Effect) != true) return false;
        if (!CommitItemTrigger(player, skillId, ticket)) return false;
        if (enforceLockstepMargin && !ticket.CooldownReset && ticket.State is { FullyRecovered: false } state)
        {
            double margin = FrameMs / 1000.0 - 1e-3;
            double readyAt = double.IsFinite(state.ReadyAt) ? state.ReadyAt + margin : now + effectiveSeconds + margin;
            var targetLedger = ItemTriggerLastAdmitted.GetOrCreateValue(player);
            targetLedger.Entries[cooldownKey] =
                (area, readyAt, state, state.UseVersion, state.ResetVersion);
            if (Volatile.Read(ref targetLedger.Area) is null)
                Interlocked.CompareExchange(ref targetLedger.Area, area, null);
        }
        else if (ItemTriggerLastAdmitted.TryGetValue(player, out var stale))
            stale.Entries.TryRemove(cooldownKey, out _);
        return true;
    }

    static bool CommitItemTrigger(Player player, ushort skillId, CooldownUseTicket ticket)
    {
        if (!ticket.CommitNativeUse(player, skillId, synchronizeProgress: true)) return false;
        if (!player.Connection.LockstepClient || !InAreaFrame(player)) return true;
        // Other publishers (including stat deltas) must also wait for this action's delimiter.
        ticket.DeferNativeRefreshUntil(player.Connection.ServerFrame + 1);
        AfterSeconds(player, 0, () =>
        {
            if (player.ProjectileActive(ticket.ProjectileEpoch)) _ = SendNativeCooldownRefresh(player);
        });
        return true;
    }

    static void PublishItemTrigger(Player player, ProjectileSession session, byte[] action, string log)
    {
        if (player.Connection.LockstepClient && InAreaFrame(player))
            _ = SendWorldRecord(player, player.Id, action, log);
        else
        {
            session.Enqueue(() => SendWorldRecord(player, player.Id, action, log));
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }
    }

    static bool ExecuteItemSpellBurstLocked(Player player, ushort skillId, SupportedGem gem, string effectId,
        (int X, int Y) centre, double now, int extraFireFlat, int baseRadius,
        int extraPhysicalMin = 0, int extraPhysicalMax = 0,
        int extraFireMin = 0, int extraFireMax = 0,
        int extraChaosMin = 0, int extraChaosMax = 0,
        bool blindOnHit = false)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        if (!TryItemTriggerCooldown(player, skillId, gem, now)) return false;

        var playerStats = CharacterPlayerStats(player);
        var combined = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(combined, stat);

        var basePacket = DamagePacket.Empty;
        void AddSpell(DamageType type, uint minStat, uint maxStat)
        {
            int min = gem.Stats.GetValueOrDefault(minStat);
            int max = gem.Stats.GetValueOrDefault(maxStat);
            if (max > 0) basePacket = basePacket.Add(type, new(min, max));
        }
        AddSpell(DamageType.Physical, Stat.SpellMinimumBasePhysicalDamage, Stat.SpellMaximumBasePhysicalDamage);
        AddSpell(DamageType.Fire, Stat.SpellMinimumBaseFireDamage, Stat.SpellMaximumBaseFireDamage);
        AddSpell(DamageType.Cold, Stat.SpellMinimumBaseColdDamage, Stat.SpellMaximumBaseColdDamage);
        AddSpell(DamageType.Lightning, Stat.SpellMinimumBaseLightningDamage, Stat.SpellMaximumBaseLightningDamage);
        AddSpell(DamageType.Chaos, Stat.SpellMinimumBaseChaosDamage, Stat.SpellMaximumBaseChaosDamage);
        if (extraFireFlat > 0)
            basePacket = basePacket.Add(DamageType.Fire, new(extraFireFlat, extraFireFlat));
        if (extraPhysicalMax > 0)
            basePacket = basePacket.Add(DamageType.Physical, new(extraPhysicalMin, extraPhysicalMax));
        if (extraFireMax > 0)
            basePacket = basePacket.Add(DamageType.Fire, new(extraFireMin, extraFireMax));
        if (extraChaosMax > 0)
            basePacket = basePacket.Add(DamageType.Chaos, new(extraChaosMin, extraChaosMax));
        bool spellDamage = effectId != DeathWalkEffect;
        if (spellDamage && Get(Stat.KeystoneBattlemage) != 0
            && WeaponIn(player, ActiveMainHand(player))?.LocalDamage is { } mainHandDamage)
            basePacket = basePacket.Add(mainHandDamage.Scale(AddedEffectiveness(player, gem.Effect, gem.Level)));
        if (spellDamage)
            basePacket = DamageStats.RawAdded(basePacket, Get, spell: true, AddedEffectiveness(player, gem.Effect, gem.Level));

        // Death Walk is a spell trigger, but its native corpse-life hit is secondary damage.
        if (!basePacket.IsZero)
        {
            int radius = SkillRadius(player, baseRadius, gem.Stats, spell: true, gem.Effect, playerStats);
            var conversion = DamageStats.Conversion(combined, Stats, attack: null);
            var modifiers = gem.Supports.SelectMany(s => s.Stats)
                .Where(s => player.PlayerLife == 0 || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
                .Select(s => (s.Key, s.Value)).ToList();
            var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
            var packet = new SkillDamageContext(spellDamage ? SkillHitKind.Spell : SkillHitKind.Secondary, playerStats).Hit(
                PlayerHitDamage.Resolve(basePacket, Get, conversion,
                    spell: spellDamage, area: true, projectile: false, supportModifiers: modifiers, skillTypes: types, secondary: !spellDamage));
            if (!packet.IsZero)
            {
                var rng = AreaRng(player);
                var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: spellDamage,
                    elementalSkill: IsElementalSkill(player, gem.Effect), area: true);
                var mods = HitResistMods(playerStats, gem.Stats);
                var penetration = Penetration.Of(playerStats, Stats, attack: false, gem.Stats);
                var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
                int critChance = SupportedCriticalChanceFor(player, gem, release: false, extraIncrease: 0,
                    weaponCritical: null, extraBaseCrit: 0, caster: playerStats);
                int baseCritMult = SupportedCriticalMultiplier(player, gem, null, playerStats);
                bool caustic = effectId == BitingBraidNovaEffect;
                var ignite = MonsterIgnites.Settings.None;
                if (effectId == FireBurstOnHitEffect)
                {
                    var rows = AilmentPanelStats.Compute(new("spell", Spell: true), basePacket, conversion, Get);
                    ignite = WithIgniteSpread(IgniteSettingsFrom(rows, "spell", Get, player),
                        playerStats, gem.Stats, spell: true, "spell");
                }
                var poison = MonsterPoisons.Settings.None;
                if (caustic)
                {
                    var profile = AilmentPanelStats.Compute(new("spell", Spell: true), basePacket, conversion, Get);
                    poison = PoisonSettingsFrom(profile, "spell", Get, applyTriggeredSpellPoison: true, player: player);
                    if (Get(Stat.GlobalPoisonOnHit) != 0) poison = poison with { TriggeredSpellPoisonsOnHit = true };
                }

                var leech = HitLeechSources(playerStats, attack: false, gem.Stats, null, melee: false);
                foreach (var (id, monster) in player.Area.MonstersNear(centre, radius).ToArray())
                {
                    if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                        || MonsterAsleep(player, id) || Dist(monster.Walk.Position(now), centre) > radius
                        || !MonsterPresent(player, id, monster))
                        continue;
                    int blockedPct = 0;
                    if (spellDamage && MonsterBlocks(monster, rng, spell: true, now, gem.Stats, attacker: playerStats, playerId: player.Id))
                    {
                        QueueMonsterTempestShieldLocked(player, monster, now);
                        blockedPct = MonsterBlockedDamagePct(monster);
                        if (blockedPct == 0) continue;
                    }
                    if (!spellDamage)
                    {
                        var rolled = HitRollModifiers.ApplyStrikeDamage(hitRolls.RollBeforeDamageMultiplier(packet, rng), false, playerStats);
                        rolled = GameEvents.WithOutgoingDamage(player, playerStats, monster, rolled);
                        var (amount, _, resistedHit, rules) = ResolveMonsterHit(monster, rolled, false, false, now, mods,
                            PenetrationAgainst(player, id, now, penetration), hitRolls.InvertsResistance(rng), rng,
                            trapOrMine: false, spell: false);
                        int chaos = MonsterHitChaosDamage(monster, resistedHit, false, now, amount, rules);
                        // Rolled before the hit is applied: a stun can give that same hit Culling Strike.
                        // Secondary damage, not an attack: no weapon stun modifiers. It is still taken as a non-spell hit.
                        StunHit secondaryStun = ItemSkillStun(player, gem, monster, amount, resistedHit, false, false, playerStats,
                            MonsterTakenComponents(monster, resistedHit, spell: false));
                        var secondaryCull = StunCullsLocked(ref secondaryStun,
                            new Cull(0, 0, CannotKill: playerStats.GetValueOrDefault(Stat.HitsCannotKillEnemies) != 0)
                            { OnlyKillsFrozen = playerStats.GetValueOrDefault(Stat.HitsCanOnlyKillFrozenEnemies) > 0 },
                            monster, playerStats, gem.Stats, now, rng);
                        if (ApplyTypedMonsterHitLocked(player, monster, amount, chaos, playerStats: playerStats,
                            cull: secondaryCull, critical: false, breakdown: resistedHit) is not { } secondary)
                            continue;
                        if (secondary is { Life: 0, StageStarts: false })
                            KilledByOwnHitLocked(player, id, monster, playerStats, gem.Stats, now, rng, gem.Effect);
                        if (secondary.Life > 0)
                            CoverInAshOnHitLocked(monster, ActorScale.Saturate((long)playerStats.GetValueOrDefault(Stat.CoverInAshOnHitPct)
                                + gem.Stats.GetValueOrDefault(Stat.CoverInAshOnHitPct) + BurningAshChance(player, playerStats, now)), now, rng);
                        if (secondary.StageStarts)
                        {
                            CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                            secondary = secondary with { StageStarts = false };
                        }
                        if (blindOnHit)
                            InflictMonsterBlind(player, id, monster, now,
                                (100, Get(Stat.BlindEffectPlusPct), BlindSeconds(Get)), rng);
                        CommitAcceptedHitLocked(player, id, monster, secondary, amount, now, effectId, playerKill: true,
                            skill: gem.Stats, stun: secondaryStun);
                        continue;
                    }
                    double arctic = MonsterArcticArmourFactor(monster, ProjectileWorldTime(player));
                    // Rolled before the hit is applied: a stun can give that same hit Culling Strike.
                    StunHit stun = default;
                    if (ApplyItemHitLocked(player, id, monster, now, playerStats, gem, false, critChance,
                        baseCritMult, criticalRoll, hitRolls, packet, mods, penetration, rng, out int damage,
                        out bool critical, out var resisted, out int multiplier, out var takenRules, leech,
                        canCull: true, blockedPct: blockedPct, ailmentsFollow: true, beforeHit: (cull, amount, parts, crit) =>
                        {
                            stun = ItemSkillStun(player, gem, monster, amount, parts, false, crit, playerStats);
                            return StunCullsLocked(ref stun, cull, monster, playerStats, gem.Stats, now, rng);
                        }) is not { } accepted)
                        continue;
                    if (damage > 0 && !accepted.StageStarts)
                        AilmentsOnHitLocked(player, id, monster, resisted, spell: true, critical, multiplier, playerStats,
                            gem.Stats, now, rng, sourceEffect: gem.Effect, poison: poison, sourceSkill: skillId, hitOrigin: centre,
                            blind: BlindHitInput.Capture(playerStats, gem.Stats));
                    if (accepted.StageStarts)
                    {
                        CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                        accepted = accepted with { StageStarts = false };
                    }
                    if (blindOnHit)
                        InflictMonsterBlind(player, id, monster, now,
                            (100, Get(Stat.BlindEffectPlusPct), BlindSeconds(Get)), rng);
                    if (accepted.Life == 0 && damage > 0 && ignite.CanIgnite(resisted))
                        KillIgnitedLocked(player, monster, ignite, critical, now, playerStats: playerStats, skillStats: gem.Stats);
                    if (accepted.Life > 0 && damage > 0 && ignite.CanIgnite(resisted))
                        IgniteOnHitLocked(session, id, monster, ignite, critical, now, default,
                            playerIgnite: true, ownIgnite: true, playerStats: playerStats, skillStats: gem.Stats);
                    if (caustic && monster.Life > 0 && RandomRolls.Chance(Get(Stat.SpellsChanceToHinderOnHitPct), 100, rng))
                        ApplyHinderLocked(monster, now, regeneration: Get(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct),
                            chaosTaken: Get(Stat.HinderEnemyChaosDamageTakenPlusPct));
                    CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, effectId, playerKill: true,
                        skill: gem.Stats, stun: stun);
                    ApplyMonsterReflectToPlayerLocked(player, id, monster, MonsterArcticPacket(resisted, arctic),
                        MonsterArcticInt(damage, arctic), critical, now, playerStats, gem.Stats, takenRules, spell: true);
                }
            }
        }

        var action = InstanceProtocol.InstantAction(player.Id, skillId, centre.X, centre.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        PublishItemTrigger(player, session, action, $"0x01ce {effectId} triggered");
        return true;
    }

    const int ItemNovaRayLimit = 24;

    static int ItemNovaSplitCount(ProjectileProfile volley) =>
        volley.CannotSplit ? 0 : Math.Min(volley.Split, ItemNovaRayLimit);

    static bool ExecuteItemAttackNovaLocked(Player player, ushort skillId, SupportedGem gem, string effectId,
        uint originTargetId, (int X, int Y) centre, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        if (!TryItemTriggerCooldown(player, skillId, gem, now)) return false;

        var playerStats = CharacterPlayerStats(player);
        var combined = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(combined, stat);
        if (SupportedHitInputsFor(player, skillId, area: false, projectile: true, capturedGem: gem) is { } inputs)
        {
            var attack = TriggeredAttackHit.Of(inputs with { Projectile = true });
            if (!attack.Hit.IsZero)
            {
                const double range = 55;
                const double rayWidth = 6;
                var rng = AreaRng(player);
                var weapon = WeaponFor(player);
                var local = weapon.LocalSources;
                var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: false,
                    elementalSkill: IsElementalSkill(player, gem.Effect)).ForWeapon(local);
                var mods = HitResistMods(playerStats, gem.Stats, local);
                var penetration = Penetration.Of(playerStats, Stats, attack: true, gem.Stats, local);
                var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
                int critChance = SupportedCriticalChanceFor(player, gem, release: false, extraIncrease: 0,
                    weaponCritical: null, extraBaseCrit: 0, caster: playerStats);
                int baseCritMult = SupportedCriticalMultiplier(player, gem, weapon, playerStats);
                var ailmentRows = AilmentPanelStats.Compute(
                    new("main_hand", Spell: false) { WeaponStats = local }, inputs.Raw, inputs.Conversion, inputs.Get);
                var poison = PoisonSettingsFrom(ailmentRows, "main_hand", Get, weapon.LocalSources,
                    projectileAttack: true, player: player);
                var leech = HitLeechSources(playerStats, attack: true, gem.Stats, weapon.LocalSources);

                var nearby = player.Area.MonstersNear(centre, range, now).ToArray();
                var volley = GatewayProjectileDefaults.Resolve(effectId, Get, 1, attack: true);
                int projCount = Math.Min(ItemNovaRayLimit, volley.Count);
                int splits = ItemNovaSplitCount(volley);
                bool converted = Get(Stat.ModifiersToNumberOfProjectilesInsteadApplyToSplitting) != 0;
                var hitSet = new HashSet<uint>();
                for (int p = 0; p < projCount; p++)
                {
                    double angle = Math.Tau * p / projCount;
                    FireRay(centre, Math.Cos(angle), Math.Sin(angle), nearby, primary: true);
                }

                bool Available(uint id, SpawnedMonster m) =>
                    !hitSet.Contains(id) && m is { Hostile: true, Dead: false, Life: > 0,
                        Invulnerable: false, Asleep: false, OwnerId: null }
                    && !MonsterAsleep(player, id) && MonsterPresent(player, id, m);

                void FireRay((int X, int Y) origin, double rx, double ry,
                    KeyValuePair<uint, SpawnedMonster>[] candidates, bool primary)
                {
                    // A converted primary has one contact at the centre, not a flight direction after a block.
                    bool atCentre = primary && converted;
                    int hitsPerRay = atCentre || volley.CannotPierce ? 1 : volley.Pierce < 0
                        ? candidates.Length : (int)Math.Min(candidates.Length, 1L + volley.Pierce);
                    for (int hit = 0; hit < hitsPerRay; hit++)
                    {
                        uint bestId = 0;
                        SpawnedMonster? bestMonster = null;
                        double bestDist = double.MaxValue;
                        foreach (var (id, m) in candidates)
                        {
                            if (atCentre)
                            {
                                if (id != originTargetId || m.Dead || m.Life == 0) continue;
                                if (!Available(id, m)) return;
                                bestId = id;
                                bestMonster = m;
                                break;
                            }
                            if (id == originTargetId || !Available(id, m)) continue;
                            var pos = m.Walk.Position(now);
                            double dx = (double)pos.X - origin.X, dy = (double)pos.Y - origin.Y;
                            double along = dx * rx + dy * ry;
                            if (!(along >= 0 && along <= range)) continue;
                            double perp = Math.Abs(dx * ry - dy * rx);
                            if (perp <= rayWidth + 4 && along < bestDist)
                            {
                                bestDist = along;
                                bestId = id;
                                bestMonster = m;
                            }
                        }
                        if (bestMonster is null)
                        {
                            // The triggering hit can kill or remove the target before the nova runs.
                            if (atCentre && splits > 0) SplitAt(origin);
                            break;
                        }
                        hitSet.Add(bestId);
                        var contact = primary && splits > 0 ? bestMonster.Walk.Position(now) : default;
                        int blockedPct = 0;
                        if (MonsterBlocks(bestMonster, rng, spell: false, now, gem.Stats, playerStats,
                            projectile: true, playerId: player.Id, weaponClass: weapon.ItemClass, weaponLocal: local))
                        {
                            QueueMonsterTempestShieldLocked(player, bestMonster, now);
                            blockedPct = MonsterBlockedDamagePct(bestMonster);
                            if (blockedPct == 0)
                            {
                                if (primary && splits > 0 && SplitAt(contact)) break;
                                continue;
                            }
                        }
                        // Rolled before the hit is applied: a stun can give that same hit Culling Strike.
                        StunHit stun = default;
                        if (ApplyItemHitLocked(player, bestId, bestMonster, now, playerStats, gem, true, critChance,
                            baseCritMult, criticalRoll, hitRolls, attack.Against(rng), mods, penetration, rng, out int damage,
                            out bool critical, out var resisted, out _, out _, leech, blockedPct: blockedPct,
                            beforeHit: (cull, amount, parts, crit) =>
                            {
                                stun = ItemSkillStun(player, gem, bestMonster, amount, parts, true, crit, playerStats,
                                    local: local, weaponClass: weapon.ItemClass);
                                return StunCullsLocked(ref stun, cull, bestMonster, playerStats, gem.Stats, now, rng);
                            }) is not { } accepted)
                            continue;
                        if (damage > 0 && !accepted.StageStarts)
                            AcceptedHitPoisonLocked(player, bestId, bestMonster, accepted, resisted, false, critical, playerStats, gem.Stats, poison, now, rng);
                        if (accepted.StageStarts)
                        {
                            CommitProjectileBossStage(session, bestId, bestMonster, session.Runtime.Now);
                            accepted = accepted with { StageStarts = false };
                        }
                        CommitAcceptedHitLocked(player, bestId, bestMonster, accepted, damage, now, effectId,
                            playerKill: true, skill: gem.Stats, stun: stun);
                        if (primary && splits > 0 && SplitAt(contact)) break;
                    }
                }

                // Match the runtime's nearest-target order. Split children may pierce but never split again.
                bool SplitAt((int X, int Y) contact)
                {
                    double reach = Math.Min(range, volley.SplitRange ?? volley.ChainRange);
                    var targets = player.Area.MonstersNear(contact, range, now).ToArray();
                    Span<(double X, double Y)> directions = stackalloc (double, double)[ItemNovaRayLimit];
                    int count = 0;
                    var ordered = targets.OrderBy(pair => DistanceSquared(pair.Value)).ThenBy(pair => pair.Key);
                    foreach (var (id, m) in ordered)
                    {
                        if (count == splits) break;
                        if (id == originTargetId || !Available(id, m)) continue;
                        double distance = Math.Sqrt(DistanceSquared(m));
                        if (!(distance <= reach)) continue;
                        var pos = m.Walk.Position(now);
                        double x = distance > 0 ? ((double)pos.X - contact.X) / distance : 1;
                        double y = distance > 0 ? ((double)pos.Y - contact.Y) / distance : 0;
                        directions[count++] = (x, y);
                    }
                    // A piercing child can hit another selected target. Never refill that slot.
                    foreach (var (x, y) in directions[..count])
                        FireRay(contact, x, y, targets, primary: false);
                    return count > 0;

                    double DistanceSquared(SpawnedMonster m)
                    {
                        var pos = m.Walk.Position(now);
                        double x = (double)pos.X - contact.X, y = (double)pos.Y - contact.Y;
                        return x * x + y * y;
                    }
                }
            }
        }

        var action = InstanceProtocol.InstantAction(player.Id, skillId, centre.X, centre.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        PublishItemTrigger(player, session, action, $"0x01ce {effectId} triggered");
        return true;
    }

    static bool ExecuteTriggeredStarfallLocked(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) source,
        SupportedGem gem, (int X, int Y) hitAt, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        if (!TryItemTriggerCooldown(player, source.Id, gem, now)) return false;

        var critical = CaptureSkillCriticalRoll(player, source.Id);
        ReleaseArrowRain(session, source.Id, source, hitAt, critical, 0, capturedSkill: gem);

        var action = InstanceProtocol.InstantAction(player.Id, source.Id, hitAt.X, hitAt.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        PublishItemTrigger(player, session, action, $"0x01ce {TriggeredStarfallEffect} triggered");
        return true;
    }

    static bool SpawnItemShockedGroundLocked(Player player, ushort skillId, SupportedGem gem, string effectId,
        (int X, int Y) centre, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        if (!TryItemTriggerCooldown(player, skillId, gem, now)) return false;

        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(
            gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 5000),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        if (duration <= 0) return false;
        int radius = SkillRadius(player, 18, gem.Stats, spell: true, gem.Effect, playerStats);
        int baseShock = gem.Stats.GetValueOrDefault(Stat.ShockedGroundBaseMagnitudeOverride) is > 0 and var mag ? mag : 15;

        if (!PlaceItemShockedGroundLocked(player, effectId, centre, now, duration, radius, baseShock, playerStats, gem.Stats)) return false;
        var action = InstanceProtocol.InstantAction(player.Id, skillId, centre.X, centre.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        PublishItemTrigger(player, session, action, $"0x01ce {effectId} triggered");
        return true;
    }

    static bool PlaceItemShockedGroundLocked(Player player, string effectId, (int X, int Y) centre, double now,
        double duration, int radius, int baseShock, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? own = null)
    {
        var session = ProjectilesFor(player);
        if (!session.Active) return false;
        PlaceAlliedShockedGroundLocked(player, centre, radius, baseShock, duration, playerStats, now, own);
        return true;
    }

    public static void PlaceAlliedShockedGroundLocked(Player player, (int X, int Y) centre, int radius,
        int baseShock, double duration, IReadOnlyDictionary<uint, int> caster, double now,
        IReadOnlyDictionary<uint, int>? own = null)
    {
        var session = ProjectilesFor(player);
        if (!session.Active || duration <= 0 || radius <= 0) return;
        var patch = new ItemShockedGroundPatch
        {
            SourceId = (ulong)Interlocked.Increment(ref NextItemShockedGroundId),
            Centre = centre,
            Radius = radius,
            EndsAt = now + duration,
            BaseShockPct = baseShock,
            Epoch = player.ProjectileEpoch,
            PlayerStats = caster,
            SkillStats = own,
        };
        var list = ItemShockedGrounds.GetOrCreateValue(player);
        list.Add(patch);

        if (GroundKindOf("Lightning") is { Art.Length: > 0 } kind)
        {
            uint id = player.TakeObjectId();
            var registration = player.RegisterProjectileObject(id);
            float scale = kind.ArtCells > 0 ? (float)(radius / kind.ArtCells) : 1f;
            var groundObj = new GroundEffectObject(centre.X, centre.Y, kind.ArtRow, kind.Art, (float)duration)
            {
                Scale = scale,
                Team = 0,
            };
            if (registration is not null)
            {
                session.Create(id, () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), groundObj.Blob()), log: "0x02bb allied shocked ground");
                long until = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now)) + ProjectileRuntime.Time(duration + .05);
                session.RemoveTrackedObject(id, registration, "0x02bd allied shocked ground end", until - session.Runtime.Now);
            }
        }

        ApplyItemShockedGroundPulseLocked(player, patch, now);
    }

    internal static void TickItemShockedGroundsLocked(Player player, double now)
    {
        if (!ItemShockedGrounds.TryGetValue(player, out var list) || list.Count == 0) return;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var patch = list[i];
            if (!player.ProjectileActive(patch.Epoch) || now >= patch.EndsAt)
            {
                patch.ClearContacts(now);
                list.RemoveAt(i);
                continue;
            }
            ApplyItemShockedGroundPulseLocked(player, patch, now);
        }
    }

    static void ApplyItemShockedGroundPulseLocked(Player player, ItemShockedGroundPatch patch, double now)
    {
        var standing = patch.Scratch;
        standing.Clear();
        int AttackerStat(uint stat) => patch.PlayerStats.GetValueOrDefault(stat)
            + (patch.SkillStats is { } own ? PanelStats.Of(stat, own.GetValueOrDefault) : 0);
        foreach (var (_, monster) in player.Area.MonstersNear(patch.Centre, patch.Radius))
        {
            if (monster is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, Invulnerable: false }
                || Dist(monster.Walk.Position(now), patch.Centre) > patch.Radius)
                continue;
            if (monster.Ailments.KeepGroundAura(MonsterElementalAilments.Kind.Shock, patch.SourceId, patch.EndsAt, now,
                AttackerStat, n => monster.Effects[n], player.Id, default, stated: patch.BaseShockPct))
                standing.Add(monster);
        }
        foreach (var monster in patch.Contacts)
            if (!standing.Contains(monster)) patch.Clear(monster, now);
        patch.Contacts.Clear();
        (patch.Contacts, patch.Scratch) = (standing, patch.Contacts);
    }

    static bool ExecuteItemBowDotLocked(Player player, ushort skillId, SupportedGem gem, string effectId,
        SpawnedMonster target, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        bool isFire = effectId == ResentmentCindersEffect;

        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(
            gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 3000),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        if (duration <= 0) return false;

        int perMin = isFire
            ? gem.Stats.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute, 20000)
            : gem.Stats.GetValueOrDefault(Stat.BasePhysicalDamageToDealPerMinute, 37500);
        double dps = perMin / 60d;
        var type = isFire ? DamageType.Fire : DamageType.Physical;
        int Get(uint stat) => ActorScale.Saturate((long)playerStats.GetValueOrDefault(stat) + gem.Stats.GetValueOrDefault(stat));
        int Own(uint stat) => gem.Stats.GetValueOrDefault(stat);
        if (DamageStats.ProhibitedOverTime(type, Get)) return false;
        // Both are Spells in the client's ActiveSkills.
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.DamageOverTimePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells);
        double multiplier = (double)Get(Stat.DotMultiplierPlus) + Get(Stat.DamageOverTimeMultiplierPlusWithSpells);
        double more = Math.Max(0, 1 + Own(Stat.SupportRapidDecayDamageOverTimePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Own(Stat.SupportEfficacyDamageOverTimePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Own(Stat.SupportReducedDurationDamagePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Own(Stat.CrueltyDamageOverTimePlusPctFinal) / 100d);
        if (isFire)
        {
            increased += (double)Get(Stat.FireDamagePlusPct) + Get(Stat.ElementalDamagePlusPct)
                + Get(Stat.FireDamageOverTimePlusPct) + Get(Stat.BurnDamagePlusPct);
            multiplier += Get(Stat.FireDotMultiplierPlus);
            more *= DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal))
                * Math.Max(0, 1 + Own(Stat.SupportBurningDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.SupportGemElementalDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.SupportChanceToIgniteFireDamagePlusPctFinal) / 100d);
        }
        else
        {
            increased += (double)Get(Stat.PhysicalDamagePlusPct) + Get(Stat.PhysicalDamageOverTimePlusPct);
            multiplier += Get(Stat.PhysicalDotMultiplierPlus);
            more *= Math.Max(0, 1 + Own(Stat.SupportBrutalityPhysicalDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Get(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal) / 100d);
        }
        dps *= Math.Max(0, 1 + increased / 100d) * Math.Max(0, 1 + multiplier / 100d)
            * more * SupportedDotMore(type, Get);
        dps = new SkillDamageContext(SkillHitKind.Spell, playerStats).OverTime(new(type, dps, duration)).DamagePerSecond;
        if (dps <= 0) return false;
        var dotState = ItemBowDots.GetOrCreateValue(target);
        double endsAt = now + duration;
        var stacks = isFire ? dotState.Fire : dotState.Physical;
        ushort buff = isFire ? CinderflameBuffRow : WeepingBlackBuffRow;
        int limit = isFire ? CinderflameLimit : WeepingBlackLimit;
        for (int i = stacks.Count - 1; i >= 0; i--)
            if (stacks[i].Until <= now)
            {
                var expired = stacks[i];
                stacks.RemoveAt(i);
                expired.Timer?.Cancel();
            }
        if (stacks.Count == limit)
        {
            var evicted = stacks[0];
            stacks.RemoveAt(0);
            evicted.Timer?.Cancel();
        }
        var stack = new BowDotStack(endsAt);
        stacks.Add(stack);
        ShowBowDot(player.Area, target.ObjectId, buff, stacks, now);

        uint targetId = target.ObjectId;
        int epoch = player.ProjectileEpoch;
        var area = player.Area;
        var frames = player.Frames;
        const double tickStep = 0.25;
        double firstTick = Math.Min(duration, tickStep);
        ScheduleTick(firstTick, firstTick, firstTick);

        void PruneStack(double at)
        {
            if (!stacks.Remove(stack)) return;
            stack.Timer = null;
            if (!target.Dead && target.Life > 0
                && area.Monsters.TryGetValue(targetId, out var live) && ReferenceEquals(live, target))
                ShowBowDot(area, targetId, buff, stacks, at);
        }

        void ScheduleTick(double offset, double elapsed, double delay)
        {
            double FallbackTime() => !double.IsNaN(frames.Time) ? frames.Time : now + offset;
            long delayFrames = AreaDelayFrames(delay);
            var owner = player.Registration.Entity;
            InArea(player, a =>
            {
                var timer = new AreaTimer
                {
                    EndFrame = a.Frame + delayFrames,
                    Owner = new EntityId(player.Id),
                    Source = CombatLifetime,
                    OnEnd = fired =>
                    {
                        if (ReferenceEquals(stack.Timer, fired)) stack.Timer = null;
                        if (!CurrentGameWork || player.Closed || player.LeavingArea
                            || !ReferenceEquals(player.Area, area)
                            || player.PlayerUpdatesState is not PlayerUpdatesState updates
                            || !PlayerUpdatesCurrent(player, updates))
                        {
                            PruneStack(FallbackTime());
                            return;
                        }
                        _ = AsPlayer(player, updates, () => RunTick(player, offset, elapsed));
                    },
                    OnCancel = () => PruneStack(FallbackTime()),
                };
                stack.Timer = timer;
                a.AddPlayerTimer(owner, timer);
            });
        }

        async Task RunTick(Player p, double offset, double elapsed)
        {
            bool killed = false;
            using (ProjectileMutation(p, advance: false))
            {
                if (!CurrentGameWork || !p.ProjectileActive(epoch) || p.Closed || p.LeavingArea
                    || !ReferenceEquals(p.Area, area))
                {
                    if (ReferenceEquals(p.Area, area)) PruneStack(AreaTime(p));
                    else area.Defer(_ => PruneStack(!double.IsNaN(frames.Time) ? frames.Time : now + offset));
                    return;
                }
                if (target.Dead || target.Life == 0 || target.NonTargetable
                    || !p.Area.Monsters.TryGetValue(targetId, out var live) || !ReferenceEquals(live, target))
                {
                    stacks.Remove(stack);
                    return;
                }
                if (!stacks.Contains(stack)) return;
                double tickNow = AreaTime(p);
                if (!target.Invulnerable)
                {
                    double raw = dps * elapsed * MonsterDotTaken(target, type, tickNow);
                    int dmg;
                    if (raw <= 0) dmg = 0;
                    else if (isFire) dmg = Math.Max(1, (int)Math.Round(raw));
                    else
                    {
                        double total = raw + stack.Carry;
                        dmg = (int)Math.Min(int.MaxValue, total);
                        stack.Carry = total - Math.Floor(total);
                    }
                    uint lifeBefore = target.Life;
                    uint shieldBefore = CaptureMonsterShieldForDotLocked(p.Area, target);
                    int lifeDmg = dmg > 0 ? ApplyMonsterDotEnergyShieldLocked(p.Area, target, dmg, chaos: false, tickNow) : 0;
                    bool stageStarts = false;
                    if (lifeDmg > 0) (target.Life, stageStarts) = TakeOwnerDamageLocked(p, target, lifeDmg);
                    target.Aggro = target.Life > 0;
                    if (target.Life == 0)
                    {
                        target.Dead = true;
                        CleanupDeadMonsterLocked(p.Area, targetId, target);
                        CollectVaalSoulAtDeathLocked(p, target);
                        killed = true;
                    }
                    ReportMonsterDotLocked(p, targetId, target, type, dmg, lifeBefore, shieldBefore, tickNow);
                    if (stageStarts) CommitBossStage(p, targetId, target, tickNow);
                }
                if (killed)
                {
                    stacks.Remove(stack);
                }
                else if (offset < duration)
                {
                    double next = Math.Min(duration, offset + tickStep);
                    ScheduleTick(next, next - offset, Math.Max(0, now + next - tickNow));
                }
                else PruneStack(tickNow);
            }
            if (killed)
            {
                SetStats(p, targetId, [(Stat.HideMiniLifeBar, 1)]);
                await MonsterKilled(p, targetId, target, byHit: false);
            }
        }

        if (!isFire) return true;
        var hitAt = target.Walk.Position(now);
        var action = InstanceProtocol.InstantAction(player.Id, skillId, hitAt.X, hitAt.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, $"0x01ce {effectId} triggered"));
        return true;
    }

    static void ShowBowDot(GameArea area, uint target, ushort buff, List<BowDotStack> stacks, double now)
    {
        int count = 0;
        double maxUntil = double.NegativeInfinity;
        for (int i = 0; i < stacks.Count; i++)
        {
            double until = stacks[i].Until;
            if (until <= now) continue;
            count++;
            if (until > maxUntil) maxUntil = until;
        }
        if (count == 0) area.Buffs.Clear(target, buff, target);
        else area.Buffs.Set(target, new(buff, target, U68: Buff.Seconds(maxUntil - now), Stacks: (ushort)count));
    }
}

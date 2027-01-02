using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string VoidShotEffect = "VoidShot";
    const string VoidShotProjectile = "Metadata/Projectiles/VoidShotProjectile";
    // BuffDefinitions row 33 (void_arrow, ShowCount=1, Visual=46).
    public const ushort VoidArrowBuffRow = 33;

    sealed class VoidArrowState
    {
        public int Held;
        public int Maximum;
        public double IntervalSeconds;
        public double LastAccruedAt = double.NegativeInfinity;
        public object? Area;
    }

    static readonly RuleTable<Player, VoidArrowState> VoidArrowStates = new();

    static int ReconcileVoidArrows(Player player, IReadOnlyDictionary<uint, int> stats, double now,
        bool scheduleStatChange = false, bool schedulePresentation = false)
    {
        int max = Math.Max(0, stats.GetValueOrDefault(Stat.MaximumVoidArrows));
        int intervalMs = stats.GetValueOrDefault(Stat.GrantVoidArrowEveryXMs);
        if (max <= 0 || intervalMs <= 0 || player.PlayerLife == 0 || InTown(player))
        {
            if (VoidArrowStates.TryGetValue(player, out var existing))
            {
                existing.Held = 0;
                existing.Maximum = 0;
                existing.IntervalSeconds = 0;
                existing.LastAccruedAt = double.NegativeInfinity;
            }
            return 0;
        }

        double interval = intervalMs / 1000d;
        var state = VoidArrowStates.GetOrCreateValue(player);
        if (!ReferenceEquals(state.Area, player.Area) || state.Maximum <= 0 || !double.IsFinite(state.LastAccruedAt))
        {
            state.Area = player.Area;
            state.Held = 0;
            state.Maximum = max;
            state.IntervalSeconds = interval;
            state.LastAccruedAt = now;
        }
        else
        {
            state.Maximum = max;
            state.IntervalSeconds = interval;
            if (state.Held > max) state.Held = max;
            if (state.Held < max && now >= state.LastAccruedAt + interval)
            {
                int gained = (int)Math.Floor((now - state.LastAccruedAt) / interval);
                if (gained > 0)
                {
                    state.Held = Math.Min(max, state.Held + gained);
                    state.LastAccruedAt = state.Held >= max ? now : state.LastAccruedAt + gained * interval;
                }
            }
        }

        if (state.Held < max)
        {
            double remaining = Math.Max(0.05, state.LastAccruedAt + interval - now);
            if (scheduleStatChange) StatsChangeIn(remaining);
            if (schedulePresentation) PresentIn(player, remaining);
        }
        return state.Held;
    }

    /// <summary>Inspects the player's current Void Arrow charge count at <paramref name="now"/>.</summary>
    public static int CurrentVoidArrowCount(Player player, double now) =>
        ReconcileVoidArrows(player, CharacterPlayerStats(player), now);

    static void ApplyVoidArrowStats(Player player, StatMap stats)
    {
        int held = ReconcileVoidArrows(player, stats, AreaTime(player), scheduleStatChange: true);
        if (held > 0) stats[Stat.CurrentVoidArrows] = held;
    }

    static Task SendVoidArrows(Player player) =>
        SendWorldRecords(player, player.Id, () => VoidArrowPresentationRecords(player));

    static byte[][]? VoidArrowPresentationRecords(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return null;
        int held = ReconcileVoidArrows(player, CharacterPlayerStats(player), AreaTime(player), schedulePresentation: true);
        if (held <= 0)
            player.Area.Buffs.Clear(player.Id, VoidArrowBuffRow, player.Id);
        else
            player.Area.Buffs.Keep(player.Id, new(VoidArrowBuffRow, player.Id,
                Stacks: (ushort)Math.Clamp(held, 0, ushort.MaxValue)));
        return null;
    }

    // Voidfletcher: when you fire an arrow with a Bow attack while holding at least 1 Void Arrow, consume 1 Void Arrow
    // and trigger Void Shot toward the aim point (50% physical converted to cold, +100% more area damage).
    static void TriggerVoidShotOnBowAttackLocked(Player player, ushort driverSkill, int driverEffect, (int X, int Y) aim, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return;
        if (!WeaponProfileFor(player, activeSet: true).Bow) return;
        if (driverEffect >= 0 && SkillsFor(player).EffectId(driverEffect) == VoidShotEffect) return;

        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active && s.Id != driverSkill
            && s.WornGrant is { EffectId: VoidShotEffect } grant && !IsInactive(player, grant.Host));
        if (source is null) return;

        var playerStats = CharacterPlayerStats(player);
        int held = ReconcileVoidArrows(player, playerStats, now);
        if (held <= 0) return;

        var gem = SupportedSkill(player, source.Id);
        int chance = gem.Stats.GetValueOrDefault(Stat.TriggerOnSkillUsePctIfYouHaveAVoidArrow);
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
            return;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        if (SupportedHitInputsFor(player, source.Id, area: true, capturedGem: gem) is not { } inputs) return;
        var weapon = WeaponFor(player);
        var snapshot = new WeaponAreaTriggerSnapshot(playerStats, inputs,
            CaptureSkillCriticalRoll(player, source.Id),
            SupportedCriticalChanceFor(player, gem, release: false, extraIncrease: 0, weaponCritical: null,
                extraBaseCrit: 0, caster: playerStats),
            SupportedCriticalMultiplier(player, gem, weapon, playerStats, AttackHand.Main),
            weapon, SupportedAccuracy(player, source.Id, AttackHand.Main));

        // Consume one Void Arrow and restart accrual timer if we were capped.
        var state = VoidArrowStates.GetOrCreateValue(player);
        bool wasFull = state.Held >= state.Maximum;
        state.Held = Math.Max(0, state.Held - 1);
        if (wasFull) state.LastAccruedAt = now;
        MarkPlayerStats(player, PlayerStatStep.SpiritCharges);
        PresentStats(player);

        var stats = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(stats, stat);
        ushort sequence = player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff;
        var origin = ProjectileSession.Vector(player.Walk.Position(now));
        var destination = ProjectileSession.Vector(aim);
        double distance = Math.Max(.001, (destination - origin).Length);
        double speed = ProjectileSpeed.CellsPerSecond(1800, playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        var profile = GatewayProjectileDefaults.Resolve(VoidShotProjectile, Get, speed, attack: true, arrows: true) with
        {
            Speed = speed,
            Acceleration = -.9 * speed * speed / (2 * distance),
            Range = distance,
            EndsAtAim = true,
            DirectDamage = false,
            CannotReturn = true,
        };
        var actor = new ProjectileActorKey(player.Id, player.ProjectileEpoch);
        int epoch = player.ProjectileEpoch;
        profile = NativeVolley(profile, Get, sequence, destination - origin, player.Id);
        session.ReleaseNow(new(profile, actor, actor, 1, origin, destination)
        {
            Payload = new ProjectileOffense(DamagePacket.Empty, false, 0, 0, 0, "Void Shot")
            {
                Effect = gem.Effect,
                SourceSkill = source.Id,
                Valid = () => player.ProjectileActive(epoch) && player.PlayerLife > 0,
                VoidShotArrival = (at, arrived) => ApplyWeaponAreaTriggerHitLocked(player, session, source.Id, gem,
                    at, 18, arrived, AttackHand.Main, "Void Shot", snapshot),
            },
        });

        var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y,
            sequence: sequence,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Void Shot triggered on bow attack"));
    }

    internal sealed record WeaponAreaTriggerSnapshot(IReadOnlyDictionary<uint, int> Stats, SupportedHitInputs Inputs,
        SkillCriticalRoll CriticalRoll, int CritChance, int BaseCritMult, SkillCatalog.Unarmed Weapon, AttackAccuracyProfile Accuracy);

    // The hit of an attack an item triggers, from the inputs every supported attack uses: the weapon's damage before any
    // increase and the skill's own share of it and of added damage. Only a random element is rolled for each target.
    readonly record struct TriggeredAttackHit(SupportedHitInputs Inputs, DamagePacket Hit, double More)
    {
        public static TriggeredAttackHit Of(SupportedHitInputs inputs, double more = 1) => new(inputs, Resolve(inputs, more), more);

        public DamagePacket Against(Random random)
        {
            var inputs = ResolveRandomElementInputs(Inputs, random);
            return ReferenceEquals(inputs, Inputs) ? Hit : Resolve(inputs, More);
        }

        static DamagePacket Resolve(SupportedHitInputs inputs, double more)
        {
            var hit = SupportedHitFrom(inputs, suppress: true);
            return more == 1 ? hit : hit.Scale(more);
        }
    }

    // Shared attack-damage area hit helper for item-triggered attack payloads (Void Shot, Tentacle Whip, Fiery Impact).
    internal static int ApplyWeaponAreaTriggerHitLocked(Player player, ProjectileSession session, ushort skillId,
        SupportedGem gem, (int X, int Y) centre, int baseRadius, double now, AttackHand hand, string label,
        WeaponAreaTriggerSnapshot? snapshot = null) =>
        ApplyWeaponAreaTriggerHitsLocked(player, session, skillId, gem, [centre], baseRadius, now, hand, label, snapshot);

    static int ApplyWeaponAreaTriggerHitsLocked(Player player, ProjectileSession session, ushort skillId,
        SupportedGem gem, ReadOnlySpan<(int X, int Y)> centres, int baseRadius, double now, AttackHand hand,
        string label, WeaponAreaTriggerSnapshot? snapshot = null)
    {
        var playerStats = snapshot?.Stats ?? CharacterPlayerStats(player);
        var weapon = hand == AttackHand.Off ? WeaponIn(player, ActiveOffHand(player)) : null;
        if ((snapshot?.Inputs ?? SupportedHitInputsFor(player, skillId, area: true, weapon, capturedGem: gem)) is not { } inputs) return 0;
        var attack = TriggeredAttackHit.Of(inputs,
            Math.Max(0, 1 + gem.Stats.GetValueOrDefault(Stat.ActiveSkillAreaDamagePlusPctFinal) / 100d));
        if (attack.Hit.IsZero) return 0;

        int radius = SkillRadius(player, baseRadius, gem.Stats, spell: false, gem.Effect, playerStats);
        var rng = AreaRng(player);
        var resolvedWeapon = snapshot?.Weapon ?? weapon ?? WeaponFor(player);
        var local = resolvedWeapon.LocalSources;
        var accuracy = snapshot?.Accuracy ?? SupportedAccuracy(player, skillId, hand);
        var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: false,
            elementalSkill: IsElementalSkill(player, gem.Effect), area: true).ForWeapon(local);
        var mods = HitResistMods(playerStats, gem.Stats, local);
        var penetration = Penetration.Of(playerStats, Stats, attack: true, gem.Stats, local);
        var criticalRoll = snapshot is null ? CaptureSkillCriticalRoll(player, skillId) : snapshot.CriticalRoll;
        int critChance = snapshot?.CritChance ?? SupportedCriticalChanceFor(player, gem, release: false, extraIncrease: 0,
            weaponCritical: hand == AttackHand.Off ? HandWeaponCritical(player, hand) : null, extraBaseCrit: 0, caster: playerStats);
        int baseCritMult = snapshot?.BaseCritMult ??
            SupportedCriticalMultiplier(player, gem, resolvedWeapon!, playerStats, hand);
        var leech = HitLeechSources(playerStats, attack: true, gem.Stats, local);
        var impale = WeaponImpaleRules(playerStats, Stats, attack: true, gem.Stats, resolvedWeapon);
        var criticalImpale = WeaponImpaleRules(playerStats, Stats, attack: true, gem.Stats, resolvedWeapon, critical: true);
        bool offHand = hand == AttackHand.Off;
        var blind = WithWeaponHandBlind(BlindHitInput.Capture(playerStats, gem.Stats, local),
            playerStats, gem.Stats, offHand);
        var ailmentStats = resolvedWeapon.ItemClass is null ? gem.Stats
            : WithWeaponHandDebuffStats(gem.Stats, playerStats, local, offHand, weaponClass: resolvedWeapon.ItemClass)
                ?? gem.Stats;
        bool melee = SkillsFor(player).HasType(gem.Effect, "Melee");
        string poisonHand = hand == AttackHand.Off ? "off_hand" : "main_hand";
        var ailmentRows = AilmentPanelStats.Compute(
            new(poisonHand, Spell: false) { WeaponStats = local }, inputs.Raw, inputs.Conversion, inputs.Get);
        var poison = PoisonSettingsFrom(ailmentRows, poisonHand, inputs.Get, local,
            projectileAttack: SkillsFor(player).HasType(gem.Effect, "Projectile"), player: player);
        int hits = 0;

        foreach (var centre in centres)
        {
            foreach (var (id, monster) in player.Area.MonstersNear(centre, radius).ToArray())
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                    || MonsterAsleep(player, id) || Dist(monster.Walk.Position(now), centre) > radius
                    || !MonsterPresent(player, id, monster))
                    continue;

                var contact = AccuracyAgainst(player, id, now, accuracy);
                int chance = AttackHitChanceAt(player, id, monster, now, contact, playerStats);
                if (!contact.CannotBeEvaded && !monster.AttackEvasion.Hits(chance, now, player.AttackAccuracyRandom))
                    continue;
                double arctic = MonsterArcticArmourFactor(monster, ProjectileWorldTime(player));
                // Rolled before the hit is applied: a stun can give that same hit Culling Strike.
                StunHit stun = default;
                if (ApplyItemHitLocked(player, id, monster, now, playerStats, gem, true, critChance,
                    baseCritMult, criticalRoll, hitRolls, attack.Against(rng), mods, penetration, rng, out int damage,
                    out bool critical, out var resisted, out int multiplier, out var takenRules, leech, canCull: true,
                    confirmChance: contact.CannotBeEvaded ? null : chance, impale: impale,
                    criticalImpale: criticalImpale, ailmentsFollow: true,
                    beforeHit: (cull, amount, mitigated, crit) =>
                    {
                        stun = OwnerStun(player, gem.Effect, monster, MonsterArcticInt(amount, arctic), mitigated,
                            melee: false, spell: false, crit, playerStats, gem.Stats,
                            localStunReduction: local?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct),
                            weaponClass: resolvedWeapon.ItemClass) with { Owner = player };
                        return StunCullsLocked(ref stun, cull, monster, playerStats, gem.Stats, now, rng);
                    }) is not { } accepted)
                    continue;
                if (damage > 0 && !accepted.StageStarts)
                {
                    AilmentsOnHitLocked(player, id, monster, resisted, spell: false, critical, multiplier, playerStats,
                        ailmentStats, now, rng, attackGains: default,
                        projectileDamage: false, projectileFreezeChance: 0,
                        sourceEffect: gem.Effect, poison: poison, sourceSkill: skillId, blind: blind, hitOrigin: centre,
                        weaponWitherChance: inputs.Secondary ? 0
                            : local?.GetValueOrDefault(Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0,
                        weaponAllDamageChills: !inputs.Secondary
                            && MasteryMechanics.WeaponAllDamageCanChill(playerStats, gem.Stats,
                                spell: false, resolvedWeapon),
                        hallowHandledByMelee: melee, secondaryHit: inputs.Secondary);
                    if (melee && !monster.Invulnerable)
                        HallowOnMeleeHit(player, monster, ailmentStats, now, playerStats);
                }
                if (accepted.StageStarts)
                {
                    CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                    accepted = accepted with { StageStarts = false };
                }
                CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, label, playerKill: true, skill: gem.Stats, stun: stun);
                ApplyMonsterReflectToPlayerLocked(player, id, monster, MonsterArcticPacket(resisted, arctic),
                    MonsterArcticInt(damage, arctic), critical, now, playerStats, gem.Stats, takenRules);
                hits++;
            }
        }
        return hits;
    }
}

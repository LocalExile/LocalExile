using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string VaalArcEffect = "VaalArc";
    const string ArcSurgingEffect = "ArcAltX";
    const ushort LuckyArcBuffRow = 1152;

    static bool PlacedArcPayload(string? effect) => effect is "Arc" or "ArcAltY";
    static bool ArcProxyEffect(string? effect) => PlacedArcPayload(effect) || effect == ArcSurgingEffect;

    static int ArcExtraRolls(Player player, string? effect, IReadOnlyDictionary<uint, int> caster) =>
        effect is "Arc" or ArcSurgingEffect or "ArcAltY" or VaalArcEffect
            ? Math.Max(caster.GetValueOrDefault(Stat.ArcExtraDamageRolls),
                player.Area.Buffs.Has(player.Id, LuckyArcBuffRow, player.Id) ? 1 : 0) : 0;

    static void ReleaseArcTotem(Player player, ProjectileSession session, TotemState.Totem totem, uint first,
        ushort sequence, Func<bool> current) => ScheduleArcProxyContact(player, session, totem.SkillId, totem.Effect,
            current, () => ReleaseArcProxy(player, session, totem.SkillId, totem.Id, totem.At, totem.BodySize,
                TotemTargetRange(player, totem.SkillId), first, sequence, totem: true));

    const double PlacedArcTargetRange = 60;

    static KeyValuePair<uint, SpawnedMonster> PlacedSpellTarget(Player player, (int X, int Y) origin,
        double radius, double now) =>
        player.Area.MonstersNear(origin, radius)
            .Where(p => ArcProxyTarget(player, p.Key, p.Value) && Dist(p.Value.Walk.Position(now), origin) <= radius)
            .OrderBy(p => Dist(p.Value.Walk.Position(now), origin)).ThenBy(p => p.Key).FirstOrDefault();

    static void ReleasePlacedArc(Player player, ProjectileSession session, PlacedSkills.Placed placed,
        KeyValuePair<uint, SpawnedMonster> triggeringEnemy, double damageMore, WorldRecordBuilder bytes, Func<bool> current)
    {
        using var distillerScope = PlacedDistillers.TryGetValue(placed, out var distiller) ? new MasterDistillerScope(distiller) : null;
        double now = ProjectileWorldTime(player);
        var target = triggeringEnemy.Value is not null ? triggeringEnemy : PlacedSpellTarget(player, placed.At, PlacedArcTargetRange, now);
        if (target.Value is null || !MonsterPresent(player, target.Key, target.Value)) return;
        var at = target.Value.Walk.Position(now);
        PlacedActionRecords(bytes, placed.Id, placed.At, at, 0x4000, 0xffff, player.MonsterOrderFlags, targetObjectId: target.Key);
        if (SkillsFor(player).EffectId(placed.Effect) == ArcSurgingEffect)
            ScheduleArcProxyContact(player, session, placed.Skill, placed.Effect, current,
                () => ReleaseSurgingPlacement(player, session, placed, target.Key, damageMore));
        else ReleaseArcProxy(player, session, placed.Skill, placed.Id, placed.At, 0, PlacedArcTargetRange,
            target.Key, 0xffff, totem: false, mine: placed.Mine, damageMore: damageMore);
    }

    sealed record PlacedArcSplit(ProjectileSession Session, uint Primary, IReadOnlySet<uint> Targets);

    static void ReleaseSurgingPlacement(Player player, ProjectileSession session, PlacedSkills.Placed placed,
        uint first, double damageMore)
    {
        double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
        if (!player.Area.Monsters.TryGetValue(first, out var primary) || !ArcProxyTarget(player, first, primary)) return;
        var at = primary.Walk.Position(now);
        if (Dist(at, placed.At) > PlacedArcTargetRange) return;
        var caster = placed.Offense?.Caster ?? CharacterPlayerStats(player);
        int range = ArcChainRange(placed.Own.GetValueOrDefault(Stat.ArcChainDistance),
            (long)placed.Own.GetValueOrDefault(Stat.ChainingRangePlusPct) + caster.GetValueOrDefault(Stat.ChainingRangePlusPct));
        var targets = ArcSplitTargets(player, first, at, now, range, ArcSplitCount(placed.Own, caster)).ToHashSet();
        targets.Add(first);
        PlacedAreaDamageLocked(player, placed, at, range, now, damageMore, currentSkill: true, spellDamage: true,
            arcSplit: new(session, first, targets));
    }

    static void ScheduleArcProxyContact(Player player, ProjectileSession session, ushort skill, int effect,
        Func<bool> current, Action release)
    {
        int delay = SkillsFor(player).EffectId(effect) == ArcSurgingEffect
            ? SupportedSkill(player, skill).Stats.GetValueOrDefault(Stat.ArcAdditionalDelayMs) : 0;
        if (delay <= 0) release();
        else session.ScheduleContact(session.Runtime.Now + ProjectileRuntime.Time(delay / 1000d),
            () => player.PlayerLife > 0 && !player.Paused && current(), release);
    }

    static void ScheduleTriggeredArc(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim,
        (int X, int Y)? brandOrigin, Func<bool> current, uint triggerTarget, SpawnedMonster? brandedTarget,
        bool extraUnnerveOnHit = false)
    {
        var sacrifice = new SacrificeUse(player, gem.Id, gem.Effect, gem.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(player, gem.Id);
        ScheduleArcContact(player, session, gem, aim, brandOrigin, current, triggerTarget, session.Runtime.Now,
            0xffff, critical, sacrifice, brandedTarget: brandedTarget, extraUnnerveOnHit: extraUnnerveOnHit);
    }

    static void ScheduleArcContact(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim,
        (int X, int Y)? brandOrigin, Func<bool> current, uint triggerTarget, long due, ushort sequence,
        SkillCriticalRoll? critical, SacrificeUse sacrifice, double damageMore = 1, int beamChains = 0,
        double hitAndAilmentMore = 1, int repeat = 0, bool suspend = false, SpawnedMonster? brandedTarget = null,
        bool extraUnnerveOnHit = false)
    {
        int suspendedArt = suspend
            ? SentSkillStat(player, gem.Id, Stat.SkillArtVariation, gem.Effect) ?? SkillArtBase.Variation(SkillsFor(player), gem.Effect,
                WornSkillArt(player, gem.Gem), SupportedSkill(player, gem.Id).Stats.GetValueOrDefault(Stat.SkillArtVariation))
            : 0;
        session.Runtime.Schedule(due, () =>
        {
            bool Current() => session.Active && current() && sacrifice.Current;
            if (!Current()) return;
            double now = ProjectileWorldTime(player);
            string? effect = SkillsFor(player).EffectId(gem.Effect);
            var source = SupportedSkill(player, gem.Id);
            if (brandedTarget is not null)
                source = source with { Stats = new Dictionary<uint, int>(source.Stats) { [Stat.SkillGetsBrandDamageCritModifiers] = 1 } };
            var caster = CharacterPlayerStats(player);
            if (effect == VaalArcEffect) ApplyLuckyArcBuff(player, gem.Id, source, caster);
            var origin = brandOrigin ?? player.Walk.Position(now);
            uint first = FirstVaalArcTarget(player, aim, now, triggerTarget);
            if (suspend)
                session.SuspendArcSpell(gem, source, origin, aim, triggerTarget, first != 0 ? sacrifice : null, damageMore,
                    hitAndAilmentMore, beamChains, suspendedArt);
            if (first == 0) return;
            var stats = MergeSkillStats(caster, source.Stats);
            int Get(uint key) => stats.GetValueOrDefault(key);
            int range = ArcChainRange(Get(Stat.ArcChainDistance), Get(Stat.ChainingRangePlusPct));
            int chains = FinalChainCount((long)Get(Stat.NumberOfChains) + beamChains, Get(Stat.SupportChainCountPlusPctFinal));
            if (effect == VaalArcEffect) VaalArcChainTargets(player, first, origin, now, range, chains, Land);
            else ArcChainTargets(player, first, origin, now, range, chains, effect == "ArcAltY", Land);

            void Land(uint victim, int remaining, (int X, int Y) from)
            {
                if (!player.Area.Monsters.TryGetValue(victim, out var target) || target.Dead || target.Life == 0) return;
                var at = target.Walk.Position(now);
                double chainMore = Math.Max(0, 1 + remaining * (Get(Stat.ArcDamagePlusPctFinalForEachRemainingChain) / 100d));
                var task = AreaSkillHitForUse(null, player, gem.Id, gem, from, at, immediate: true, sequence: sequence,
                    repeat: repeat, radiusOverride: 1, damageMore: damageMore, criticalRoll: critical, sacrifice: sacrifice,
                    triggeredCurrent: Current, scheduledSession: session, targetFilter: (id, _) => id == victim,
                    hitAndAilmentMore: hitAndAilmentMore * chainMore, brandedTarget: brandedTarget,
                    extraUnnerveOnHit: extraUnnerveOnHit, triggeredSpellSource: source);
                if (!task.IsCompleted) throw new InvalidOperationException("Scheduled Arc hit must not yield.");
                task.GetAwaiter().GetResult();
            }
        });
    }

    static void ApplyLuckyArcBuff(Player player, ushort skillId, SupportedGem source,
        IReadOnlyDictionary<uint, int> caster)
    {
        if (SkillsFor(player).EffectId(source.Effect) != VaalArcEffect) return;
        double duration = SkillDurationModifiers.Seconds(source.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => caster.GetValueOrDefault(key), key => source.Stats.GetValueOrDefault(key),
            DurationKinds(player, source.Effect) | SkillDurationModifiers.Kinds.Buff);
        if (duration > 0)
            player.Area.Buffs.Set(player.Id, new(LuckyArcBuffRow, player.Id, skillId, Values: [1], U68: Buff.Seconds(duration)));
    }

    static uint FirstVaalArcTarget(Player player, (int X, int Y) aim, double now, uint triggerTarget = 0)
    {
        if (triggerTarget != 0 && player.Area.Monsters.TryGetValue(triggerTarget, out var enemy)
            && ArcProxyTarget(player, triggerTarget, enemy)) return triggerTarget;
        return player.Area.MonstersNear(aim, PlacedArcTargetRange)
            .Where(p => ArcProxyTarget(player, p.Key, p.Value))
            .Select(p => (p.Key, Distance: Dist(p.Value.Walk.Position(now), aim)))
            .Where(p => p.Distance <= PlacedArcTargetRange)
            .OrderBy(p => p.Distance).ThenBy(p => p.Key).Select(p => p.Key).FirstOrDefault();
    }

    // Shared Vaal Arc chain release for totem/trap/mine proxies: the Lucky Arc buff belongs to the owner,
    // while each branch hit resolves through the proxy's own hit pipeline.
    static void ReleaseVaalArcProxy(Player player, ProjectileSession session, ushort skillId,
        SupportedGem source, (int X, int Y) origin, (int X, int Y) aim, uint first, Func<bool> current,
        IReadOnlyDictionary<uint, int> caster, double damageMore,
        Action<uint, double, (int X, int Y)> land)
    {
        bool Current() => session.Active && current();
        if (!Current()) return;
        double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
        ApplyLuckyArcBuff(player, skillId, source, caster);
        first = FirstVaalArcTarget(player, aim, now, first);
        if (first == 0) return;
        var stats = MergeSkillStats(caster, source.Stats);
        int Get(uint key) => stats.GetValueOrDefault(key);
        int range = ArcChainRange(Get(Stat.ArcChainDistance), Get(Stat.ChainingRangePlusPct));
        int chains = FinalChainCount(Get(Stat.NumberOfChains), Get(Stat.SupportChainCountPlusPctFinal));
        VaalArcChainTargets(player, first, origin, now, range, chains, (victim, remaining, from) =>
        {
            if (!Current()) return;
            if (!player.Area.Monsters.TryGetValue(victim, out var target) || target.Dead || target.Life == 0) return;
            double chainMore = Math.Max(0, 1 + remaining * (Get(Stat.ArcDamagePlusPctFinalForEachRemainingChain) / 100d));
            land(victim, damageMore * chainMore, from);
        });
    }

    static void ScheduleVaalArc(Player player, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) aim, uint target, ushort sequence, int castMs, double acceptedAt, VaalUseReservation paid,
        Func<bool> current)
    {
        double spellAreaRelease = Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
        using (ProjectileMutation(player, advance: false))
        {
            var session = ProjectilesFor(player);
            var source = SupportedSkill(player, gem.Id);
            var sacrifice = new SacrificeUse(player, gem.Id, gem.Effect, gem.Gem);
            double castSeconds = castMs / 1000d;
            double contact = acceptedAt + castSeconds * spellAreaRelease;
            int repeats = SpellRepeats(player, gem.Id, gem.Effect);
            bool Current() => current() && PlayerStateAllowsAction(player)
                && player.ActionInterruptionGeneration == paid.RecoveryGeneration
                && SameTriggerSource(source, SupportedSkill(player, gem.Id));
            for (int repeat = 0; repeat <= repeats; repeat++)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(contact + castSeconds * repeat));
                ScheduleArcContact(player, session, gem, aim, null, Current, target, due, sequence,
                    paid.CriticalRoll, sacrifice, hitAndAilmentMore: paid.PactDamageMore, repeat: repeat);
            }
        }
    }

    static bool ArcProxyTarget(Player player, uint id, SpawnedMonster m) =>
        m is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, Asleep: false, Invulnerable: false, WorldHidden: false }
        && MinionMayTarget(m) && !MonsterAsleep(player, id);

    static void ReleaseArcProxy(Player player, ProjectileSession session, ushort skillId, uint emitter,
        (int X, int Y) origin, int bodySize, double targetRange, uint first, ushort sequence,
        bool totem, bool mine = false, double damageMore = 1)
    {
        double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
        if (!player.Area.Monsters.TryGetValue(first, out var initial) || !ArcProxyTarget(player, first, initial)
            || Dist(initial.Walk.Position(now), origin) > targetRange) return;

        var skill = SupportedSkill(player, skillId);
        var ownerStats = CharacterPlayerStats(player);
        var caster = totem ? TotemCasterStats(ownerStats) : PlacedCasterStats(ownerStats);
        var blind = BlindHitInput.Capture(caster, skill.Stats);
        var stats = MergeSkillStats(caster, skill.Stats);
        int Get(uint name) => GolemStat(stats, name);
        var inputs = SupportedHitInputsFor(player, skillId, area: false, totem: totem);
        if (inputs is null) return;
        var damageContext = new SkillDamageContext(SkillHitKind.Spell, caster);
        var hit = damageContext.Hit(SupportedHitFrom(inputs, suppress: false));
        var ignite = SupportedIgnite(player, skillId, spell: true, caster, capturedInputs: inputs);
        var poison = SupportedPoison(player, skillId, spell: true, caster, capturedInputs: inputs);
        var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
        var penetration = Penetration.Of(caster, Stats, false, skill.Stats);
        if (!totem)
        {
            penetration = WithPlacedPenetration(penetration, caster, skill.Stats, mine);
            poison = poison with { PlacedChance = Get(Stat.TrapsAndMinesPctChanceToPoison) };
        }
        var resistance = HitResistMods(caster, skill.Stats);
        var hitRolls = HitRollsFor(caster).ForSkill(skill.Stats.GetValueOrDefault, spell: true,
            elementalSkill: IsElementalSkill(player, skill.Effect));
        int range = ArcChainRange(Get(Stat.ArcChainDistance), Get(Stat.ChainingRangePlusPct));
        int chains = FinalChainCount(Get(Stat.NumberOfChains), Get(Stat.SupportChainCountPlusPctFinal));
        string? effect = SkillsFor(player).EffectId(skill.Effect);
        // A totem's hits are the totem's: the owner's luck while shocked or after a recent block or suppress is the
        // owner's state, not the totem's. Placed Arc mines are the player's own hits and keep it.
        var skillRolls = (totem ? hitRolls with { ElementalExtraRolls = 0, FireExtraRolls = 0, ColdExtraRolls = 0, LightningExtraRolls = 0 }
            : hitRolls).WithSkillLuck(ArcExtraRolls(player, effect, caster));
        void Land(uint id, int remaining, (int X, int Y) from)
        {
            using var _source = DamageSourceScope.Enter(SkillDamageSource(player, skillId, "totem"));
            if (!player.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) return;
            if (m.Invulnerable) return;
            int blockedPct = MonsterBlocks(m, AreaRng(player), spell: true, now, skill.Stats, caster, player.Id)
                ? MonsterBlockedDamagePct(m) : -1;
            if (blockedPct == 0) return;
            double more = damageMore * Math.Max(0, 1 + remaining * (Get(Stat.ArcDamagePlusPctFinalForEachRemainingChain) / 100d));
            uint lifeBefore = m.Life;
            var addedPhysical = PoachersAddedPhysical(m, now);
            var contactHit = addedPhysical.IsZero ? hit : damageContext.Hit(
                SupportedHitFrom(inputs, suppress: false, addedPhysical: addedPhysical));
            if (EnemyOnLowLife(m))
                contactHit = contactHit.Scale(DamageFactor(Get(Stat.AxeMasteryHitAndAilmentDamagePlusPctFinalVsEnemiesOnLowLife)));
            var rolled = WithConditionalSupportDamageLocked(player, skill.Stats, false, m,
                GameEvents.WithOutgoingDamage(player, caster, m, skillRolls.RollBeforeDamageMultiplier(contactHit.Scale(more), AreaRng(player))), now);
            int chance = CriticalChanceOn(player, id, SupportedCriticalChance(player, skillId),
                SupportedCriticalChanceVsBlinded(player, skillId, false),
                SupportedCriticalChanceVsGround(player, skillId, false), applyTargetStateFactors: false);
            chance = TargetStateCriticalChance(player, m, chance, caster, skill.Stats, spell: true,
                includeFullLifeIncrease: true, at: now, targetId: id);
            bool twiceCritical = false;
            bool crit = CanCritTarget(m, caster, now)
                && RollCriticalStrike(player, chance, out twiceCritical, skill.Stats, attack: false,
                    skillRoll: criticalRoll, playerStats: caster);
            rolled = hitRolls.Against(m, now).ForCriticalStrike(crit, caster, skill.Stats).ApplyDamageMultiplier(rolled, AreaRng(player));
            rolled = HitRollModifiers.ApplyStrikeDamage(rolled, crit, caster);
            var (damage, _, mitigated, takenRules) = ResolveMonsterHit(m, rolled, crit, false, now, resistance,
                PenetrationAgainst(player, id, now, penetration),
                hitRolls.InvertsResistance(AreaRng(player)), AreaRng(player), trapOrMine: !totem,
                cannotSuppress: TargetStateModifiers.CannotSuppressSpell(m, now, player.Id, caster, skill.Stats));
            int criticalMultiplier = crit
                ? CriticalMultiplierOn(m, SupportedCriticalMultiplier(player, skillId), now, caster, skill.Stats, player) : 100;
            if (crit) damage = DamageModel.CriticalDamage(damage, BifurcatedCriticalMultiplier(criticalMultiplier, twiceCritical));
            int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell: true, now, damage, takenRules);
            bool cannotKill = Get(Stat.HitsCannotKillEnemies) != 0;
            var cull = Cull.Of(null, skill.Stats, crit, spell: true) with
            {
                RecoverLifePct = 0,
                CannotKill = cannotKill,
                OnlyKillsFrozen = Get(Stat.HitsCanOnlyKillFrozenEnemies) > 0,
            };
            if (blockedPct > 0)
            {
                ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage, chaosDamage, now, allyAt: from, cannotKill: cull.PreventsKill(m, now), byMinion: true, byTotem: totem, skillStats: skill.Stats);
                return;
            }
            // Before the hit is applied: its stun can give it Culling Strike.
            var stun = OwnerStun(player, skill.Effect, m, StunDamage(player, m, damage), mitigated, melee: false,
                spell: true, crit, caster, skill.Stats).NotThePlayers();
            cull = StunCullsLocked(ref stun, cull, m, caster, skill.Stats, now, AreaRng(player));
            if (ApplyTypedMonsterHitLocked(player, m, damage, chaosDamage, allyAt: from, cull: cull,
                critical: crit, breakdown: mitigated) is not { } accepted) return;
            if (ElementalOverloadCritLocked(player, skillId, effect, ownerStats, crit) is { } overload)
                session.Packet(overload);
            if (totem)
            {
                ArcaneSurgeOnSpellHitLocked(player, ownerStats, m);
                LeechFromTotemHitLocked(player, m, damage, now, ownerStats, crit);
                var totemTaken = MonsterTakenComponents(m, mitigated, spell: true, now, takenRules);
                var sourceTotem = FindTotemById(player, emitter);
                GrantTotemSelfLeechLocked(player, sourceTotem, m, totemTaken, damage, lifeBefore, crit,
                    HitLeechSources(caster, attack: false, skill.Stats, null, melee: false), now);
                if (sourceTotem is not null) TotemElementalMapThornsOnHitLocked(player, sourceTotem, id, m, mitigated, Get, crit, now);
            }
            if (mine) LeechPlacedMineHitLocked(player, m, mitigated, spell: true, damage, now, caster, crit, id, takenRules);
            if (damage > 0)   // a killing hit inflicts its ailments too
            {
                AilmentsOnHitLocked(player, id, m, mitigated, true, crit, criticalMultiplier, caster, skill.Stats, now, AreaRng(player),
                    attackGains: default, sourceEffect: skill.Effect, sourceSkill: skillId, blind: blind, hitOrigin: from, attackerSize: bodySize,
                    attackerHasReversedStat: false, playerHit: false, poison: RepeatAilment(poison, more),
                    decay: new(totem ? DecayActor.Totem : mine ? DecayActor.Mine : DecayActor.Trap,
                        totem ? emitter : 0, More: damageMore),
                    who: totem ? CombatActors.Totem : mine ? CombatActors.Mine : CombatActors.Trap);
                if ((crit ? ignite.CriticalMax : ignite.Max) > 0)
                    foreach (var packet in IgniteOnHitLocked(player, id, m, RepeatAilment(ignite, more), crit, now, playerIgnite: false) ?? [])
                        session.World(id, packet);
            }
            WriteSpellProxyHit(session, emitter, sequence, id, m, from, now, mitigated, damage, crit, accepted.Life);
            if (accepted.StageStarts)
            {
                CommitProjectileBossStage(session, id, m, session.Runtime.Now);
                accepted = accepted with { StageStarts = false };
            }
            if (totem) TotemKillLocked(m, accepted.Life);
            else OwnedKillLocked(m, accepted.Life);
            CommitAcceptedHitLocked(player, id, m, accepted, damage, now, totem ? "Arc totem" : "placed Arc", playerKill: false,
                stun: stun, skill: skill.Stats, killerId: emitter);
            if (accepted.Life == 0 && m.Hostile)
                ReleasePlacedAnnihilationLocked(player, id, m, skill.Effect, skill.Stats, caster, now);
        }

        if (effect == ArcSurgingEffect)
        {
            var at = initial.Walk.Position(now);
            var splitTargets = ArcSplitTargets(player, first, at, now, range, ArcSplitCount(skill.Stats, caster)).ToArray();
            Land(first, 0, origin);
            foreach (uint target in splitTargets) Land(target, 0, at);
        }
        else ArcChainTargets(player, first, origin, now, range, chains, effect == "ArcAltY", Land);
    }

    static void WriteSpellProxyHit(ProjectileSession session, uint emitter, ushort sequence, uint id, SpawnedMonster monster,
        (int X, int Y) from, double now, DamagePacket mitigated, int damage, bool critical, uint life)
    {
        var at = monster.Walk.Position(now);
        byte code = HitCode(mitigated, damage, monster.MaxLife, critical || life == 0);
        ushort flags = (ushort)(0x4200 | HitTypeFlag(code) | (critical ? 0x0020 : 0));
        byte kind = 3, angle = HitAngle(at.X - from.X, at.Y - from.Y);
        ConsumeNativeKnockbackLocked(monster, ref flags, ref kind, ref angle, out ushort u3c, out ushort u3e);
        session.World(emitter, InstanceProtocol.ActionHit(emitter, sequence, id, flags: flags,
            kind: kind, code: code, angle: angle, u3c: u3c, u3e: u3e));
    }

    static int ArcChainRange(int distance, long increased) =>
        (int)Math.Clamp(Math.Round(distance * (1 + increased / 100d)), 0, int.MaxValue);

    static int ArcSplitCount(IReadOnlyDictionary<uint, int> skill, IReadOnlyDictionary<uint, int> caster) =>
        Math.Min(256, FinalChainCount((long)skill.GetValueOrDefault(Stat.ProjectileNumberToSplit)
            + caster.GetValueOrDefault(Stat.ProjectileNumberToSplit)
            + skill.GetValueOrDefault(Stat.NumberOfChains) + caster.GetValueOrDefault(Stat.NumberOfChains),
            ActorScale.Saturate((long)skill.GetValueOrDefault(Stat.SupportChainCountPlusPctFinal)
                + caster.GetValueOrDefault(Stat.SupportChainCountPlusPctFinal))));

    static IEnumerable<uint> ArcSplitTargets(Player player, uint primary, (int X, int Y) at, double now, int range, int splits) =>
        player.Area.MonstersNear(at, range).Where(p => p.Key != primary && ArcProxyTarget(player, p.Key, p.Value))
            .Select(p => (Id: p.Key, Distance: Dist(p.Value.Walk.Position(now), at)))
            .Where(p => p.Distance <= range).OrderBy(p => p.Distance).ThenBy(p => p.Id).Take(splits).Select(p => p.Id);

    static void ArcChainTargets(Player player, uint first, (int X, int Y) origin, double now, int range, int chains,
        bool canOscillate, Action<uint, int, (int X, int Y)> land)
    {
        var mainTargets = canOscillate ? null : new HashSet<uint>();
        uint current = first, previous = 0;
        for (int remaining = chains; ; remaining--)
        {
            var at = player.Area.Monsters[current].Walk.Position(now);
            mainTargets?.Add(current);
            land(current, remaining, origin);
            if (remaining == 0) break;
            var nearby = player.Area.MonstersNear(at, range).Where(p => p.Key != current && (canOscillate || p.Key != previous)
                    && ArcProxyTarget(player, p.Key, p.Value))
                .Select(p => (Id: p.Key, Distance: Dist(p.Value.Walk.Position(now), at)))
                .Where(p => p.Distance <= range).OrderBy(p => p.Distance).ThenBy(p => p.Id).ToList();
            if (nearby.Count == 0) break;
            uint next = nearby[0].Id;
            if (nearby.Skip(1).FirstOrDefault(p => mainTargets?.Contains(p.Id) != true) is { Id: > 0 } secondary)
                land(secondary.Id, remaining - 1, at);
            origin = at;
            previous = current;
            current = next;
        }
    }

    static void VaalArcChainTargets(Player player, uint first, (int X, int Y) origin, double now, int range, int chains,
        Action<uint, int, (int X, int Y)> land)
    {
        var targeted = new HashSet<uint> { first };
        var pending = new Queue<(uint Id, int Remaining, (int X, int Y) From)>();
        pending.Enqueue((first, chains, origin));
        while (pending.TryDequeue(out var branch))
        {
            if (!player.Area.Monsters.TryGetValue(branch.Id, out var monster) || !ArcProxyTarget(player, branch.Id, monster)) continue;
            var at = monster.Walk.Position(now);
            land(branch.Id, branch.Remaining, branch.From);
            if (branch.Remaining == 0) continue;
            var next = player.Area.MonstersNear(at, range)
                .Where(p => !targeted.Contains(p.Key) && ArcProxyTarget(player, p.Key, p.Value))
                .Select(p => (Id: p.Key, Distance: Dist(p.Value.Walk.Position(now), at)))
                .Where(p => p.Distance <= range).OrderBy(p => p.Distance).ThenBy(p => p.Id).Take(2);
            foreach (var target in next)
            {
                targeted.Add(target.Id);
                pending.Enqueue((target.Id, branch.Remaining - 1, at));
            }
        }
    }
}

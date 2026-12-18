using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed record MinionDamageScaling(double HitMore, double AilmentMore, IReadOnlyDictionary<uint, int> Overrides);
    static readonly RuleTable<GolemState.Ability, MinionDamageScaling> MinionDamageScalings = new();

    static GolemState.Ability CurrentMinionHit(GolemState.Ability accepted, GolemState.Ability current)
    {
        if (!MinionDamageScalings.TryGetValue(accepted, out var scaling)) return current;
        var stats = new Dictionary<uint, int>(current.Stats);
        foreach (var pair in scaling.Overrides) stats[pair.Key] = pair.Value;
        return MinionDamageScale(current, scaling.HitMore, scaling.AilmentMore, stats, accepted.RepeatCriticalRoll,
            accepted.Radius, accepted.RepeatDoubleDamageChance);
    }

    static readonly RuleTable<GolemState.Golem, Dictionary<ushort, int>> MinionRuthlessCounts = new();
    const ushort CloneMomentumBuffRow = 2220;
    sealed class CloneMomentum(PlayerWalk walk, double now)
    {
        public PlayerWalk Walk = walk;
        public (double Moving, int Teleports) Travel = walk.ObserveTravel(now);
        public int Stacks;
    }

    static readonly RuleTable<GolemState.Golem, CloneMomentum> CloneMomenta = new();

    static void RefreshCloneMomentum(Player player, GolemState.Golem clone, double now)
    {
        if (!CloneMomenta.TryGetValue(clone, out var momentum)) return;
        if (GolemStat(clone.Own, Stat.SupportMomentumMaxStacks) <= 0)
        {
            player.Area.Buffs.Clear(clone.Id, CloneMomentumBuffRow, clone.Id);
            RemoveMinionStatBuffs(player, clone, momentum);
            CloneMomenta.Remove(clone);
            return;
        }
        var walk = clone.Monster.Walk;
        var travel = walk.ObserveTravel(now);
        if ((!ReferenceEquals(walk, momentum.Walk) || travel != momentum.Travel || walk.Moving(now))
            && momentum.Stacks > 0)
        {
            momentum.Stacks = 0;
            player.Area.Buffs.Clear(clone.Id, CloneMomentumBuffRow, clone.Id);
        }
        momentum.Walk = walk;
        momentum.Travel = travel;
    }

    static GolemState.Ability ApplyCloneMomentum(Player player, GolemState.Golem clone, GolemState.Action action,
        GolemState.Ability ability, double now)
    {
        if (clone.Definition.Kind != "Clone" || ability.Attack.Spell || action.RepeatIndex != 0
            || !SkillsFor(player).IsAttack(ability.Effect)) return ability;
        int Own(uint stat) => GolemStat(clone.Own, stat);
        int maximum = Math.Clamp(Own(Stat.SupportMomentumMaxStacks), 0, 100);
        int gained = Math.Clamp(Own(Stat.CountAsMomentumPlusIfNotChannelled), 0, maximum);
        if (gained == 0) return ability;
        RefreshCloneMomentum(player, clone, now);
        var state = CloneMomenta.GetValue(clone, _ => new(clone.Monster.Walk, now));
        int stacks = Math.Min(state.Stacks, maximum);
        if (stacks > 0)
        {
            double increased = 100d + clone.Monster.Mods.Effects[Stat.AttackSpeedPlusPct]
                + GolemStat(ability.Stats, Stat.AttackSpeedPlusPct);
            double factor = Math.Max(10, increased) / Math.Max(10, increased + stacks * (double)Own(Stat.SupportMomentumAttackSpeedPlusPctPerStack));
            ability = ability with { Attack = ability.Attack with { Seconds = Math.Max(.1, ability.Attack.Seconds * factor) } };
        }
        if (clone.Monster.Walk.Moving(now)) return ability;
        int next = Math.Min(maximum, stacks + gained);
        state.Stacks = next == maximum ? 0 : next;
        System.Diagnostics.Debug.Assert(state.Stacks >= 0 && state.Stacks < maximum);
        if (state.Stacks == 0)
        {
            player.Area.Buffs.Clear(clone.Id, CloneMomentumBuffRow, clone.Id);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.SupportMomentumBaseBuffDurationMs),
                Own, _ => 0, SkillDurationModifiers.Kinds.Buff);
            AddMinionStatBuff(player, clone, state, SwiftnessBuffRow, clone.Id,
                new Dictionary<uint, int>
                {
                    [Stat.BaseMovementVelocityPlusPct] = next * Own(Stat.SupportMomentumMovementSpeedPlusPctPerStackRemoved)
                }, duration);
        }
        else
            player.Area.Buffs.Set(clone.Id, BuffRows.Spec(CloneMomentumBuffRow, clone.Id, null) with { Stacks = (ushort)state.Stacks });
        return ability;
    }
    /// <summary>Fills this type's game data at startup, after the supports (the world loader, before the Gateway listens).</summary>
    public static void LoadMinionSupportsData() => MinionSupportRules = LoadMinionSupportRules();

    static IReadOnlyDictionary<string, GemSupports.Effect> MinionSupportRules = default!;
    static IReadOnlyDictionary<string, GemSupports.Effect> LoadMinionSupportRules() =>
        Supports.Effects.Where(e => e.Id is "SupportMultistrike" or "SupportMeleeSplash" or "SupportRuthless" or "SupportSpellEcho" or "SupportViciousProjectiles")
            .ToDictionary(e => e.Id);

    static bool MinionSupportMatches(int effectRow, string id)
    {
        if (Supports.Of(effectRow) is not { } effect || !MinionSupportRules.TryGetValue(id, out var rule)) return false;
        var types = effect.Types.ToHashSet();
        return GemSupports.Matches(rule.Allowed, types, true) && !GemSupports.Matches(rule.Excluded, types, false);
    }

    static bool MinionMultistrikeMatches(Player player, GolemState.Golem fighter, int effect)
    {
        // The delegated Living Lightning skill admits the support before the summon uses its lower-level zap action.
        if (fighter.Definition.Kind == LivingLightningFamily && effect == LivingLightningZapEffect)
            effect = SkillsFor(player).EffectRow(LivingLightningTriggeredEffect);
        return MinionSupportMatches(effect, "SupportMultistrike");
    }

    static bool MinionMelee(Player player, GolemState.Ability a) =>
        MonsterAttackIsMelee(a.Attack) && a.Projectile is null && SkillsFor(player).IsMelee(a.Effect);

    static int MinionMeleeRepeats(Player player, GolemState.Golem fighter, GolemState.Ability ability, Func<uint, int> own)
    {
        if (own(Stat.DisableAttackRepeats) != 0 || own(Stat.DisableSkillRepeats) != 0) return 0;
        int native = ability.Effect == 2671 ? Math.Clamp(GolemStat(ability.Stats, Stat.SkillRepeatCount), 0, 8) : 0;
        int support = MinionMultistrikeMatches(player, fighter, ability.Effect)
            ? Math.Clamp(own(Stat.BaseMeleeAttackRepeatCount), 0, 3) : 0;
        return native + support;
    }

    static int MinionNativeSpellRepeats(GolemState.Ability ability) => ability.Effect switch
    {
        3239 => Math.Clamp(GolemStat(ability.Stats, Stat.BaseSpellRepeatCount), 0, 8),
        _ when SpectreIncaLaser(ability.Effect) => Math.Clamp(GolemStat(ability.Stats, Stat.SkillRepeatCount), 0, 8),
        _ => 0,
    };

    static int MinionSpellEchoRepeats(Player player, int effect, Func<uint, int> own)
    {
        // Monster GrantedEffects (e.g. monster_projectile_spell) omit player-gem ActiveSkillType.Multicastable (21),
        // while Raise Spectre already passes SupportSpellEcho stats when linked; still honour Excluded skill types.
        if (AscendedSentinelTrigger(effect) || !MinionSupportRules.TryGetValue("SupportSpellEcho", out var rule)
            || Supports.Of(effect) is not { } info) return 0;
        if (GemSupports.Matches(rule.Excluded, info.Types.ToHashSet(), false)) return 0;
        return SpellRepeats(player, effect, own);
    }

    static GolemState.Ability MinionDamageScale(GolemState.Ability original, double hitMore, double ailmentMore,
        IReadOnlyDictionary<uint, int>? stats = null, int? criticalRoll = null, double? radius = null,
        int? repeatDoubleDamageChance = null)
    {
        var scaled = original with
        {
            Attack = original.Attack with { Damage = original.Attack.Damage.Scale(hitMore) },
            Stats = stats ?? original.Stats,
            Radius = radius ?? original.Radius,
            RepeatCriticalRoll = criticalRoll ?? original.RepeatCriticalRoll,
            RepeatDoubleDamageChance = repeatDoubleDamageChance ?? original.RepeatDoubleDamageChance,
        };
        if (MinionHitProfiles.TryGetValue(original, out var profile))
        {
            MonsterIgnites.Settings Scale(MonsterIgnites.Settings s) => s with
            { Min = s.Min * ailmentMore, Max = s.Max * ailmentMore,
                CriticalMin = s.CriticalMin * ailmentMore, CriticalMax = s.CriticalMax * ailmentMore };
            var p = profile.Poison;
            MinionHitProfiles.Add(scaled, profile with { Ignite = Scale(profile.Ignite), Bleed = Scale(profile.Bleed),
                Poison = p with { Min = p.Min * ailmentMore, Max = p.Max * ailmentMore,
                    CriticalMin = p.CriticalMin * ailmentMore, CriticalMax = p.CriticalMax * ailmentMore } });
        }
        if (MinionChargeUses.TryGetValue(original, out var use)) MinionChargeUses.Add(scaled, use);
        MinionDamageScalings.TryGetValue(original, out var previous);
        var overrides = previous is null ? new Dictionary<uint, int>() : new(previous.Overrides);
        if (stats is not null)
            foreach (var pair in stats)
                if (!original.Stats.TryGetValue(pair.Key, out int before) || before != pair.Value)
                    overrides[pair.Key] = pair.Value;
        MinionDamageScalings.Add(scaled, new(hitMore * (previous?.HitMore ?? 1),
            ailmentMore * (previous?.AilmentMore ?? 1), overrides));
        return scaled;
    }

    // The host keeps pending actions across a module reload, but their hit profiles belong to this load.
    // Each fighter has its own original abilities and can run only one repeat sequence at a time.
    sealed record MinionEcho(int Count, int DoubleChance);
    static readonly RuleTable<GolemState.Ability, MinionEcho> MinionEchoes = new();

    static bool MinionEchoCurrent(Player player, GolemState.Golem fighter, GolemState.Action action)
    {
        if (action.RepeatCriticalRoll is null || action.Original?.Attack.Spell == false) return true;
        if (action.Original is not { } original || !MinionEchoes.TryGetValue(original, out var echo)) return false;
        int Own(uint n) => GolemStat(fighter.Own, n);
        // Eligibility of the original effect is fixed for this load. The linked supports can change.
        return echo.DoubleChance == Own(Stat.SpellEchoPlusChanceDoubleDamagePctFinal)
            && echo.Count == SpellRepeats(player, original.Effect, Own);
    }

    static GolemState.Ability MinionSupportAction(Player player, GolemState.Golem fighter, GolemState.Action action)
    {
        var original = action.Original ?? action.Ability;
        int Own(uint n) => GolemStat(fighter.Own, n);
        if (original.Attack.Spell)
        {
            int nativeRepeats = MinionNativeSpellRepeats(original);
            int repeats = Own(Stat.DisableSkillRepeats) != 0 ? 0
                : MinionSpellEchoRepeats(player, original.Effect, Own) + nativeRepeats;
            if (action.RepeatIndex == 0 && repeats > 0)
            {
                MinionEchoes.AddOrUpdate(original, new(repeats, Own(Stat.SpellEchoPlusChanceDoubleDamagePctFinal)));
                action.Original = original;
                action.RepeatsRemaining = repeats;
                if (nativeRepeats == 0) action.RepeatCriticalRoll = AreaRng(player).Next(10_000);
            }
            if (action.RepeatCriticalRoll is not int roll) return original;
            bool finalRepeat = action.RepeatIndex > 0 && action.RepeatsRemaining == 0;
            int extraArea = RepeatSpellAreaIncrease(Own, action.RepeatIndex, finalRepeat);
            return MinionEchoHit(fighter, original, roll, GreaterEchoHitMore(action.RepeatIndex, Own), extraArea,
                finalRepeat ? Own(Stat.SpellEchoPlusChanceDoubleDamagePctFinal) : 0);
        }
        if (!MinionMelee(player, original)) return original;
        if (action.RepeatIndex == 0)
        {
            action.Original = original;
            action.RepeatsRemaining = MinionMeleeRepeats(player, fighter, original, Own);
            if (action.RepeatsRemaining > 0)
            {
                var effects = fighter.Monster.Mods.Effects;
                action.RepeatCriticalRoll = effects[Stat.Of("cannot_crit")] == 0 && effects[Stat.AlwaysCrit] == 0
                    ? AreaRng(player).Next(10_000) : 0;
            }
            if (action.RepeatsRemaining > 0 && Own(Stat.RepeatTargetSelectionDistanceFromInitialTargetBias) > 0)
            {
                action.RepeatInitialAim = action.Aim;
                action.RepeatTargets = new uint[action.RepeatsRemaining + 1];
                action.RepeatTargets[0] = action.Target;
                action.RepeatSeed = (uint)AreaRng(player).Next(1, ushort.MaxValue + 1);
            }
            action.UseDamageMore = MinionSupportMatches(original.Effect, "SupportRuthless")
                ? RuthlessBlowMore(MinionRuthlessCounts.GetValue(fighter, _ => []), original.Skill, Own) : 1;
            action.UseAilmentMore = action.UseDamageMore == 1 ? 1
                : Math.Max(0, 1 + Own(Stat.SupportRuthlessBlowAilmentDamageFromMeleeHitsPlusPctFinal) / 100d);
        }
        double more = MinionRepeatDamageMore(action.RepeatIndex, Own);
        IReadOnlyDictionary<uint, int> stats = original.Stats;
        if (action.UseDamageMore != 1 && Stat.SupportRuthlessBigHitStunBaseDurationOverrideMs is var stun)
            stats = new Dictionary<uint, int>(stats) { [stun] = Own(Stat.SupportRuthlessBigHitStunBaseDurationOverrideMs) };
        return MinionDamageScale(original, action.UseDamageMore * more, action.UseAilmentMore * more, stats, action.RepeatCriticalRoll);
    }

    // Some spectres cast one effect and hit with another. Carry only the accepted repeat modifiers
    // across that boundary, keeping the impact's own damage, base radius and skill stats.
    static GolemState.Ability MinionEchoImpact(GolemState.Golem fighter, GolemState.Action cast, GolemState.Ability impact)
    {
        if (cast.Ability.RepeatCriticalRoll is not int roll || cast.Original is not { } original
            || !MinionDamageScalings.TryGetValue(cast.Ability, out var scaling)) return impact;
        const uint area = Stat.BaseSkillAreaOfEffectPlusPct;
        int extraArea = GolemStat(cast.Ability.Stats, area) - GolemStat(original.Stats, area);
        return MinionEchoHit(fighter, impact, roll, scaling.HitMore, extraArea, cast.Ability.RepeatDoubleDamageChance);
    }

    static GolemState.Ability MinionEchoHit(GolemState.Golem fighter, GolemState.Ability original, int roll,
        double hitMore, int extraArea, int doubleChance)
    {
        IReadOnlyDictionary<uint, int>? spellStats = null;
        double? radius = null;
        if (extraArea != 0)
        {
            const uint areaKey = Stat.BaseSkillAreaOfEffectPlusPct;
            spellStats = new Dictionary<uint, int>(original.Stats)
            {
                [areaKey] = ActorScale.Saturate((long)GolemStat(original.Stats, areaKey) + extraArea),
            };
            radius = GolemSkillRadius(fighter, original.Effect, original.Id, fighter.Monster.Mods.Effects,
                spellStats.GetValueOrDefault);
        }
        return MinionDamageScale(original, hitMore, 1, spellStats, roll, radius, doubleChance);
    }

    static double MinionRepeatDamageMore(int index, Func<uint, int> own) => index == 0 ? 1
        : Math.Max(0, 1 + own(index switch
        {
            1 => Stat.MultistrikeDamagePlusPctFinalOnFirstRepeat,
            2 => Stat.MultistrikeDamagePlusPctFinalOnSecondRepeat,
            _ => Stat.MultistrikeDamagePlusPctFinalOnThirdRepeat
        }) / 100d);

    static bool RepeatMinionActionLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (fighter.Repeat is not { } repeat) return false;
        fighter.Repeat = null;
        int Own(uint n) => GolemStat(fighter.Own, n);
        if (repeat.Generation != fighter.Monster.ActionGeneration || repeat.RepeatsRemaining <= 0 || repeat.Original is not { } a
            || Own(Stat.DisableSkillRepeats) != 0) return false;
        if (a.Attack.Spell ? MinionNativeSpellRepeats(a) <= 0 && !MinionEchoCurrent(player, fighter, repeat)
            : MinionMeleeRepeats(player, fighter, a, Own) <= 0) return false;
        var at = fighter.Monster.Walk.Position(now);
        var targets = player.Area.MonstersNear(at, a.Attack.Range).Where(p => p.Value.Hostile && !p.Value.Dead && p.Value.Life > 0
            && !p.Value.Invulnerable && !p.Value.Asleep && !MonsterAsleep(player, p.Key)
            && MinionAbilityCanReach(player, p.Value, a)
            && Dist(at, p.Value.Walk.Position(now)) <= a.Attack.Range + LivingCollision.Size(p.Value));
        int bias = Own(Stat.RepeatTargetSelectionDistanceFromInitialTargetBias);
        var target = repeat.RepeatTargets is { } visits && bias > 0
            ? targets.OrderBy(p =>
            {
                int count = 0;
                for (int i = 0; i <= repeat.RepeatIndex; i++)
                    if (visits[i] == p.Key) count++;
                long score = MeleeRepeatTargetScore(count, bias, repeat.RepeatInitialAim, p.Value.Walk.Position(now));
                return (score, p.Key ^ (16807u * repeat.RepeatSeed));
            }).FirstOrDefault()
            : targets.OrderBy(p => p.Key == repeat.Target ? 0 : 1).ThenBy(p => Dist(at, p.Value.Walk.Position(now))).FirstOrDefault();
        if (target.Value is null && !a.Attack.Spell) return false;
        GolemReserveLocked(player, fighter, a, target.Value is null ? repeat.Target : target.Key,
            target.Value ?? repeat.Victim, target.Value?.Walk.Position(now) ?? repeat.Aim, now);
        fighter.Pending!.Original = a;
        fighter.Pending.RepeatIndex = repeat.RepeatIndex + 1;
        fighter.Pending.RepeatInitialAim = repeat.RepeatInitialAim;
        fighter.Pending.RepeatTargets = repeat.RepeatTargets;
        fighter.Pending.RepeatSeed = repeat.RepeatSeed;
        if (fighter.Pending.RepeatTargets is { } history)
            history[fighter.Pending.RepeatIndex] = target.Key;
        fighter.Pending.RepeatsRemaining = repeat.RepeatsRemaining - 1;
        fighter.Pending.RepeatCriticalRoll = repeat.RepeatCriticalRoll;
        fighter.Pending.UseDamageMore = repeat.UseDamageMore;
        fighter.Pending.UseAilmentMore = repeat.UseAilmentMore;
        return true;
    }
}

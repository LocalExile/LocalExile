/// <summary>What an ability may target. The current BossKits selection only uses enemy-targeted attacks; the other values
/// are reserved for encounter abilities that do not need a hostile target.</summary>
enum AbilityTarget
{
    Enemy,
    Self,
    Ally,
}

/// <summary>Static description of one selectable monster ability. It is derived from a <see cref="MonsterKitSkill"/> and
/// carries no per-monster state, so a kit can cache its definitions.</summary>
sealed record AbilityDefinition(
    int Effect,
    double Range,
    double MinRange = 0,
    double Cooldown = 0,
    int CooldownGroup = 0,
    int PhaseMask = 0,
    AbilityTarget Target = AbilityTarget.Enemy,
    bool RequiresLineOfSight = false,
    bool IsTrigger = false,
    int TriggerThreshold = 0,
    double Weight = 1.0,
    bool Ranged = false,
    bool Teleport = false,
    bool Barrage = false)
{
    /// <summary>Builds the definition of a kit skill without changing the kit. The min range is the stricter of the kit
    /// entry and its use row, so the selector does not have to know both.</summary>
    public static AbilityDefinition FromKit(MonsterKitSkill skill)
    {
        var attack = skill.Attack;
        double minRange = attack.Use is { MinRange: > 0 } use
            ? Math.Max(skill.MinRange, use.MinRange)
            : skill.MinRange;
        return new(
            skill.Effect,
            attack.Range,
            minRange,
            skill.CooldownSeconds,
            skill.CooldownGroup,
            PhaseMask: 0,
            Target: AbilityTarget.Enemy,
            RequiresLineOfSight: attack is { Ranged: true, NoSightRequired: false, Summon: null }
                && attack.Projectile?.Lobbed != true,
            IsTrigger: skill.TriggerThreshold > 0,
            TriggerThreshold: skill.TriggerThreshold,
            Weight: 1.0,
            Ranged: attack.Ranged,
            Teleport: skill.IsTeleport,
            Barrage: skill.IsBarrage);
    }

    /// <summary>A definition for an attack that is not part of a kit (a plain monster's only swing, or a fallback).</summary>
    public static AbilityDefinition FromAttack(MonsterAttack attack, int effect = 0) => new(
        effect,
        attack.Range,
        attack.Use?.MinRange ?? 0,
        Cooldown: 0,
        CooldownGroup: 0,
        PhaseMask: 0,
        Target: AbilityTarget.Enemy,
        RequiresLineOfSight: attack is { Ranged: true, NoSightRequired: false, Summon: null }
            && attack.Projectile?.Lobbed != true,
        IsTrigger: false,
        TriggerThreshold: 0,
        Weight: 1.0,
        Ranged: attack.Ranged);
}

/// <summary>Everything a selector needs for one decision. It is a value so the hot path can pass it without allocating,
/// and it deliberately contains no packet, frame, or scheduler state.</summary>
readonly record struct MonsterAbilityContext(
    Player? Player,
    uint MonsterId,
    SpawnedMonster Monster,
    double Now,
    double Distance,
    Func<MonsterAttack, bool>? Usable = null,
    bool CachedAreaLists = false,
    bool RangedBlocked = false);

/// <summary>One kit slot with its current cooldown state. The definition is static; the rest changes every pass.</summary>
readonly record struct MonsterAbilitySlot(
    AbilityDefinition Definition,
    MonsterAttack Attack,
    int Index,
    double ReadyAt,
    double GroupReadyAt,
    double TriggerDamage,
    bool Special);

/// <summary>One scored input. Gates return 0 or 1; preferences return a value that the selector turns into a rank. The
/// name and value are kept for traces and parity diagnostics.</summary>
sealed record Consideration(
    string Name,
    Func<MonsterAbilityContext, MonsterAbilitySlot, double> Score,
    double Weight = 1.0)
{
    public double Evaluate(MonsterAbilityContext context, MonsterAbilitySlot slot) =>
        Score(context, slot) * Weight;
}

/// <summary>The chosen ability and why. The considerations list is the trace a later debug view and the parity harness
/// read; it is not used by the current consumer.</summary>
sealed record AbilityChoice(
    AbilityDefinition Ability,
    MonsterAttack Attack,
    double Score,
    IReadOnlyList<(string Name, double Score)> Considerations);

interface IAbilitySelector
{
    MonsterAttack? Select(in MonsterAbilityContext context);
}

/// <summary>One stateful prelude that may take the turn before the regular rotation. Policies are ordered and
/// composable; the selector does not know which concrete policy fired.</summary>
interface IAbilityPolicy
{
    string Name { get; }
    MonsterAttack? Select(in MonsterAbilityContext context);
}

sealed class TeleportOpenerPolicy : IAbilityPolicy
{
    public static TeleportOpenerPolicy Instance { get; } = new();
    public string Name => "opener";
    public MonsterAttack? Select(in MonsterAbilityContext context) => BossKits.Opener(context);
}

sealed class DefaultBurstPolicy : IAbilityPolicy
{
    public static DefaultBurstPolicy Instance { get; } = new();
    public string Name => "burst";
    public MonsterAttack? Select(in MonsterAbilityContext context) => BossKits.Burst(context);
}

sealed class MeleeWalkUpPolicy : IAbilityPolicy
{
    public static MeleeWalkUpPolicy Instance { get; } = new();
    public string Name => "walk-up";
    public MonsterAttack? Select(in MonsterAbilityContext context) =>
        BossKits.WalkUp(context.Monster, context.Now, context.Distance, context.Usable);
}

/// <summary>Boss-specific restrictions kept out of the generic selector. The selector asks whether a policy allows an
/// effect; the policy owns the Arakaali phase knowledge.</summary>
static class MonsterAbilityPolicies
{
    public static bool Allows(SpawnedMonster monster, int effect) =>
        !BossKits.IsArakaaliPhase(monster) || Arakaali.Allowed(monster, effect);
}

/// <summary>The selector seam used by the planner: the utility selector, with the diagnostic breakdown when a monster is
/// traced. The legacy heuristic is gone; the parity corpus that proved the utility choice stays in the tests.</summary>
static class MonsterAbilitySelection
{
    public static MonsterAttack? Select(in MonsterAbilityContext context)
    {
        if (context.Player is { } player && MonsterAiTrace.Tracing(player, context.MonsterId))
        {
            var choice = UtilityAbilitySelector.Default.Choose(context);
            MonsterAiTrace.Record(player, context.MonsterId, context.Now, "ability", choice is null ? "none"
                : $"0x{choice.Attack.SkillId:x4} score={choice.Score:0.###} ("
                    + string.Join(", ", choice.Considerations.Select(c => $"{c.Name}={c.Score:0.##}")) + ")");
            return choice?.Attack;
        }
        return UtilityAbilitySelector.Default.Select(context);
    }
}

/// <summary>Data-driven ability selection. Gates are a product: any zero removes the ability. Among the survivors the
/// utility is a lexicographic rank encoded as a number, mirroring the old heuristic's tier, last-used time, and kit
/// first-effect order so the selector replacement is behavior-preserving. Later work can replace the rank with tuned
/// weights without changing the seam.</summary>
sealed class UtilityAbilitySelector : IAbilitySelector
{
    public static UtilityAbilitySelector Default { get; } = new();

    /// <summary>The ordered preludes. They are policies rather than branches so a boss or a later stage can add one
    /// without editing the rotation.</summary>
    public IReadOnlyList<IAbilityPolicy> Policies { get; init; } =
    [
        TeleportOpenerPolicy.Instance,
        DefaultBurstPolicy.Instance,
        MeleeWalkUpPolicy.Instance,
    ];

    public MonsterAttack? Select(in MonsterAbilityContext context) => SelectCore(context, out _, out _, out _);

    /// <summary>The diagnostic path. <see cref="Select"/> deliberately avoids this allocation; traces are opt-in.</summary>
    public AbilityChoice? Choose(in MonsterAbilityContext context)
    {
        var attack = SelectCore(context, out int best, out double score, out string? policy);
        if (attack is null) return null;
        if (policy is not null) return ChoiceFor(context, attack, 1, [("policy:" + policy, 1)]);
        if (best < 0) return ChoiceFor(context, attack, 0, [("policy:fallback", 0)]);
        var entry = context.Monster.Kit[best];
        var slot = SlotOf(context, best);
        List<(string Name, double Score)> considerations = new(MonsterAbilityConsiderations.Gates.Count);
        foreach (var gate in MonsterAbilityConsiderations.Gates)
            considerations.Add((gate.Name, gate.Evaluate(context, slot)));
        return new(AbilityDefinition.FromKit(entry), entry.Attack, score, considerations);
    }

    MonsterAttack? SelectCore(in MonsterAbilityContext context, out int best, out double score, out string? policy)
    {
        best = -1;
        score = 0;
        policy = null;
        var monster = context.Monster;
        if (StagedAttack.HeldGeneral(monster)) return null;
        if (monster.Kit.Count == 0)
            return MonsterCandidateCues.IsPayloadOnly(monster.Variety, monster.Attack?.Effect) ? null : monster.Attack;

        // The stateful preludes are shared with the legacy selector: a form's teleport opener, a ranged default burst,
        // and a melee walk-up all spend or keep kit state, so both selectors must use the same code.
        for (int i = 0; i < Policies.Count; i++)
            if (Policies[i].Select(context) is { } attack && BossKits.SkillUsable(context, attack))
            {
                policy = Policies[i].Name;
                return attack;
            }

        best = BestRotation(context, out score);
        return best >= 0 ? monster.Kit[best].Attack : BossKits.SelectFallback(context);
    }

    /// <summary>The kit slot the legacy comparison would keep, or -1 when none is eligible. It mirrors
    /// <c>BossKits.ChooseCore</c>'s rotation exactly; the preludes were already handled.</summary>
    internal static int BestRotation(in MonsterAbilityContext context, out double score, SpawnedMonster? target = null)
    {
        score = double.NegativeInfinity;
        var monster = context.Monster;
        var kit = monster.Kit;
        int count = kit.Count;

        double lastSpecial = monster.LastSpecialAt, lastPlain = monster.LastPlainAt;
        if (lastSpecial == 0 && lastPlain == 0 && monster.KitReadyAt.Count > 0)
        {
            for (int i = 0; i < count; i++)
            {
                var entry = kit[i];
                if (!monster.KitReadyAt.TryGetValue(entry.Effect, out double at)) continue;
                if (entry.CooldownSeconds > 0)
                    lastSpecial = Math.Max(lastSpecial, Math.Min(context.Now, at - entry.CooldownSeconds));
                else if (at <= context.Now)
                    lastPlain = Math.Max(lastPlain, at);
            }
        }
        bool plainFirst = lastSpecial > 0 && lastSpecial >= lastPlain;
        var slots = monster.KitReadyAtSlot;
        bool useSlots = slots is not null && slots.Length == count;
        var cdGroups = monster.KitCooldownGroupReadyAt;
        int firstEffect = kit[0].Effect;

        // Kits are small in practice; keep the common path on the stack and fall back to the heap for a modded kit
        // large enough to risk a stack overflow.
        Span<bool> eligible = count <= 128 ? stackalloc bool[count] : new bool[count];
        eligible.Clear();
        Span<double> ready = count <= 128 ? stackalloc double[count] : new double[count];
        Span<int> tier = count <= 128 ? stackalloc int[count] : new int[count];
        int eligibleCount = 0;
        for (int i = 0; i < count; i++)
        {
            var entry = kit[i];
            if (entry.ContinuationOnly) continue;
            var attack = entry.Attack;
            if (target is not null && !Game.MonsterAttackCanReach(target, attack)) continue;
            if (attack.Range < context.Distance) continue;
            if (BossKits.BlocksRanged(attack, context.RangedBlocked)) continue;
            double minRange = attack.Use is { MinRange: > 0 } use
                ? Math.Max(entry.MinRange, use.MinRange)
                : entry.MinRange;
            if (minRange > 0 && context.Distance < minRange) continue;
            double used = useSlots ? slots![i] : monster.KitReadyAt.GetValueOrDefault(entry.Effect);
            bool special = entry.CooldownSeconds > 0;
            if (special && used > context.Now) continue;
            if (special && entry.CooldownGroup > 0 && cdGroups is not null
                && cdGroups.GetValueOrDefault(entry.CooldownGroup) > context.Now) continue;
            int tierOf = entry.TriggerThreshold > 0 ? 2 : special ? 1 : 0;
            if (tierOf == 2 && monster.KitDamageTaken.GetValueOrDefault(entry.Effect) < entry.TriggerThreshold)
                continue;
            if (!MonsterAbilityPolicies.Allows(monster, entry.Effect)) continue;
            if (!BossKits.SkillUsable(context, attack)) continue;
            if (entry.Effect == Game.MercenaryDivineRetribution)
            {
                score = double.PositiveInfinity;
                return i;
            }
            eligible[i] = true;
            ready[i] = used;
            tier[i] = tierOf;
            eligibleCount++;
        }
        if (eligibleCount == 0) return -1;

        // Tier dominates the time rank, and the time rank dominates the first-effect tie-break. The scale makes the
        // ordering exact without relying on float magnitudes of the server clock.
        double tierWeight = 2.0 * eligibleCount + 2.0;
        int best = -1;
        double bestScore = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            if (!eligible[i]) continue;
            int usedRank = 0;
            for (int j = 0; j < count; j++)
                if (eligible[j] && ready[j] < ready[i]) usedRank++;
            int tierRank = tier[i] == 2 ? 3 : plainFirst ? 2 - tier[i] : tier[i];
            double candidate = tierRank * tierWeight - usedRank * 2.0
                + (kit[i].Effect == firstEffect ? 1.0 : 0.0);
            if (candidate > bestScore)
            {
                bestScore = candidate;
                best = i;
            }
        }
        score = bestScore;
        return best;
    }

    static MonsterAbilitySlot SlotOf(in MonsterAbilityContext context, int index)
    {
        var monster = context.Monster;
        var entry = monster.Kit[index];
        var slots = monster.KitReadyAtSlot;
        bool useSlots = slots is not null && slots.Length == monster.Kit.Count;
        double used = useSlots ? slots![index] : monster.KitReadyAt.GetValueOrDefault(entry.Effect);
        double group = entry.CooldownGroup > 0
            ? monster.KitCooldownGroupReadyAt?.GetValueOrDefault(entry.CooldownGroup) ?? 0
            : 0;
        return new(AbilityDefinition.FromKit(entry), entry.Attack, index, used, group,
            monster.KitDamageTaken.GetValueOrDefault(entry.Effect), entry.CooldownSeconds > 0);
    }

    static AbilityChoice ChoiceFor(in MonsterAbilityContext context, MonsterAttack attack, double score,
        IReadOnlyList<(string Name, double Score)> considerations)
    {
        var definition = DefinitionFor(context.Monster, attack);
        return new(definition, attack, score, considerations);
    }

    static AbilityDefinition DefinitionFor(SpawnedMonster monster, MonsterAttack attack)
    {
        foreach (var entry in monster.Kit)
            if (entry.Attack.SkillId == attack.SkillId)
                return AbilityDefinition.FromKit(entry);
        return AbilityDefinition.FromAttack(attack);
    }
}

/// <summary>The standard gates, mirroring the filters <c>BossKits.ChooseCore</c> applies before it ranks a skill.</summary>
static class MonsterAbilityConsiderations
{
    public static readonly Consideration InRange = new("in_range",
        (context, slot) => context.Distance <= slot.Definition.Range ? 1 : 0);

    public static readonly Consideration AboveMinRange = new("above_min_range",
        (context, slot) => slot.Definition.MinRange <= 0 || context.Distance >= slot.Definition.MinRange ? 1 : 0);

    public static readonly Consideration LineOfSight = new("line_of_sight",
        (context, slot) => !context.RangedBlocked || !slot.Definition.RequiresLineOfSight ? 1 : 0);

    public static readonly Consideration CooldownReady = new("cooldown_ready",
        (context, slot) => !slot.Special || slot.ReadyAt <= context.Now ? 1 : 0);

    public static readonly Consideration CooldownGroupReady = new("cooldown_group_ready",
        (context, slot) => !slot.Special || slot.Definition.CooldownGroup <= 0 || slot.GroupReadyAt <= context.Now
            ? 1
            : 0);

    public static readonly Consideration PhaseAllowed = new("phase_allowed",
        (context, slot) => MonsterAbilityPolicies.Allows(context.Monster, slot.Definition.Effect) ? 1 : 0);

    public static readonly Consideration TriggerReady = new("trigger_ready",
        (context, slot) => slot.Definition.TriggerThreshold <= 0
            || slot.TriggerDamage >= slot.Definition.TriggerThreshold
                ? 1
                : 0);

    public static readonly Consideration Usable = new("usable",
        (context, slot) => BossKits.SkillUsable(context, slot.Attack) ? 1 : 0);

    public static readonly IReadOnlyList<Consideration> Gates =
    [
        InRange, AboveMinRange, LineOfSight, CooldownReady, CooldownGroupReady, PhaseAllowed, TriggerReady, Usable,
    ];
}

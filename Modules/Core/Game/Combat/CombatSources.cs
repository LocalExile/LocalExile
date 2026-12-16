public static partial class Game
{
    static string DeliveryActor(SkillDelivery delivery) => delivery switch
    {
        SkillDelivery.Totem => CombatActors.Totem,
        SkillDelivery.Trap => CombatActors.Trap,
        SkillDelivery.Mine => CombatActors.Mine,
        _ => CombatActors.Self,
    };

    internal static CombatSourceContext SkillSource(Player player, ushort id, int effect,
        string actor = CombatActors.Self, int depth = 0, CombatSourceFlags flags = default)
    {
        string? name = null;
        if (effect >= 0)
        {
            var skills = SkillsFor(player);
            name = skills.EffectId(effect);
            if (skills.IsAttack(effect)) flags |= CombatSourceFlags.Attack;
            if (skills.IsSpell(effect)) flags |= CombatSourceFlags.Spell;
            if (skills.IsMelee(effect)) flags |= CombatSourceFlags.Melee;
            if (skills.IsArea(effect)) flags |= CombatSourceFlags.Area;
            if (skills.IsProjectile(effect)) flags |= CombatSourceFlags.Projectile;
        }
        return CombatSourceContext.Create(id, name, effect, flags, actor, depth);
    }

    internal static CombatSourceContext ExecutionSource(Player player, ushort id, int effect, SkillDelivery delivery,
        CombatSourceContext captured = default)
    {
        if (captured.ExecutionId == 0) captured = CombatSourceScope.Current;
        string actor = DeliveryActor(delivery);
        bool triggered = delivery == SkillDelivery.Trigger;
        if (captured.ExecutionId != 0 && captured.SkillId == id && captured.GrantedEffectRow == effect
            && (!triggered || captured.IsTriggered) && (actor == CombatActors.Self || captured.SourceActor == actor))
            return captured;
        return SkillSource(player, id, effect, actor, triggered ? Math.Max(1, TriggerDepth) : TriggerDepth);
    }

    static CombatSourceContext SecondaryArea(CombatSourceContext origin, string tag, bool reflected = false)
    {
        if (origin.ExecutionId == 0) origin = CombatSourceContext.Create();
        return origin with
        {
            Flags = CombatSourceFlags.Secondary | CombatSourceFlags.Area | (origin.Flags &
                (CombatSourceFlags.Triggered | CombatSourceFlags.Attack | CombatSourceFlags.Spell
                    | CombatSourceFlags.Melee | CombatSourceFlags.Projectile))
                | (reflected ? CombatSourceFlags.Reflected : 0),
            SourceTag = tag,
        };
    }

    static CombatSourceContext MinionSource(Player player, MonsterAttack attack)
    {
        if (CombatSourceScope.Current is { SourceActor: CombatActors.Minion } flight) return flight;
        var flags = attack.Secondary ? CombatSourceFlags.Secondary : attack.Spell ? CombatSourceFlags.Spell : CombatSourceFlags.Attack;
        if (!attack.Spell && !attack.Ranged) flags |= CombatSourceFlags.Melee;
        return SkillSource(player, attack.SkillId, attack.Effect ?? -1, CombatActors.Minion, flags: flags);
    }

    static int DurationMs(double seconds) => double.IsNaN(seconds) || seconds <= 0 ? 0
        : (int)Math.Clamp(Math.Round(1000 * seconds), 0, int.MaxValue);

    static CombatSourceContext TriggeredSource(Player player, ushort id, int effect, CombatSourceContext parent = default)
    {
        if (parent.ExecutionId == 0) parent = CombatSourceScope.Current;
        return SkillSource(player, id, effect, depth: Math.Max(TriggerDepth, parent.Depth + 1));
    }

    static void ReportElementalAilments(Player player, SpawnedMonster target, List<MonsterElementalAilments.Effect> effects)
    {
        if (!GameEvents.AilmentApplied.Any) return;
        foreach (var effect in effects) ReportElementalAilment(player, target, effect);
    }

    static void ReportElementalAilment(Player player, SpawnedMonster target, MonsterElementalAilments.Effect? effect,
        CombatSourceContext source = default)
    {
        if (!GameEvents.AilmentApplied.Any || effect is null) return;
        string name = effect.Kind switch
        {
            MonsterElementalAilments.Kind.Chill => "chill",
            MonsterElementalAilments.Kind.Freeze => "freeze",
            _ => "shock",
        };
        ReportAilment(player, target.ObjectId, target, name, effect.Magnitude, 0, effect.Until - effect.From, effect.From, source);
    }

    static void ReportAilment(Player player, uint id, SpawnedMonster target, string ailment, double magnitude,
        double dps, double seconds, double now, CombatSourceContext source = default)
    {
        if (!GameEvents.AilmentApplied.Any) return;
        if (source.ExecutionId == 0) source = CombatSourceScope.Current;
        source = source with { SourceTag = ailment };
        GameEvents.RunAilmentApplied(new(player, id, target, ailment, source, magnitude, dps, DurationMs(seconds), now));
    }
}

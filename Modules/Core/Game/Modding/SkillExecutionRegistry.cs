using GameServer.Core.Projectiles;

public enum SkillDelivery { Direct, Trigger, Trap, Mine, Totem }
public sealed record SkillExecution(Player Player, ushort SkillId, Game.SupportedGem Skill,
    (int X, int Y) From, (int X, int Y) Aim, uint TargetId, ushort Sequence, SkillDelivery Delivery,
    uint Emitter = 0, int Repeat = 0, int Stage = 0, double DamageMore = 1)
{
    internal SkillCriticalRoll? CriticalRoll { get; init; }
    public CombatSourceContext Source { get; init; } = Game.ExecutionSource(Player, SkillId, Skill.Effect, Delivery);
    internal CombatSourceContext ResolvedSource => Game.ExecutionSource(Player, SkillId, Skill.Effect, Delivery, Source);
}

/// <summary>Callbacks run synchronously on the game timeline after native admission and payment.
/// A channel gains a stage on each paid interval until MaxStages.</summary>
public sealed record SkillHandler(Action<SkillExecution> Execute)
{
    public bool GroundPlaceable { get; init; }
    public int MaxStages { get; init; } = int.MaxValue;
    public Action<SkillExecution>? OnChannelStart { get; init; }
    public Action<SkillExecution>? OnChannelTick { get; init; }
    public Action<SkillExecution>? OnChannelStage { get; init; }
    public Action<SkillExecution>? OnChannelRelease { get; init; }
    public Action<SkillExecution>? OnChannelCancel { get; init; }
}

public static partial class GameHooks
{
    public static IDisposable RegisterSkillHandler(string owner, string effectId, Action<SkillExecution> handler) =>
        RegisterSkillHandler(owner, effectId, new SkillHandler(handler));

    public static IDisposable RegisterSkillHandler(string owner, string effectId, SkillHandler handler) =>
        SkillExecutionRegistry.Register(owner, effectId, handler);

    public static IDisposable RegisterSupportModifier(string owner, string supportEffectId,
        Func<Player, ushort, GemSupports.Applied, Game.SupportedGem, Game.SupportedGem> rule) =>
        SkillExecutionRegistry.RegisterSupport(owner, supportEffectId, rule);

    public static IDisposable RegisterProjectileSkill(string owner, string effectId, Game.ProjectileSkillDefinition definition) =>
        SkillExecutionRegistry.RegisterProjectile(owner, effectId, definition);
}

public static class SkillExecutionRegistry
{
    internal sealed record Entry(long Id, string Owner, SkillHandler Handler)
    {
        public bool Invoke(SkillExecution context, Action<SkillExecution>? callback)
        {
            if (callback is null) return true;
            var source = context.ResolvedSource;
            if (source != context.Source) context = context with { Source = source };
            using var scope = new CombatSourceScope(source);
            return GameEventOwners.Guard(Owner, nameof(SkillHandler), () => callback(context));
        }
    }

    static long next;
    static readonly GameEvent<Func<string, Entry?>> handlers = new();
    static readonly GameEvent<Func<Player, ushort, GemSupports.Applied, Game.SupportedGem, Game.SupportedGem>> supports = new();
    static readonly GameEvent<Func<string, Game.ProjectileSkillDefinition?>> projectiles = new();
    internal static long Revision => handlers.Revision + supports.Revision + projectiles.Revision;

    internal static IDisposable Register(string owner, string effectId, SkillHandler handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(effectId);
        ArgumentNullException.ThrowIfNull(handler.Execute);
        var entry = new Entry(Interlocked.Increment(ref next), owner, handler);
        return GameEventOwners.Own(owner, handlers.Add(owner, id => effectId == id ? entry : null));
    }

    internal static IDisposable RegisterSupport(string owner, string supportEffectId,
        Func<Player, ushort, GemSupports.Applied, Game.SupportedGem, Game.SupportedGem> rule)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(supportEffectId);
        ArgumentNullException.ThrowIfNull(rule);
        return GameEventOwners.Own(owner, supports.Add(owner, (player, skill, support, gem) =>
            support.Effect.Id == supportEffectId ? rule(player, skill, support, gem) : gem));
    }

    internal static IDisposable RegisterProjectile(string owner, string effectId, Game.ProjectileSkillDefinition definition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(effectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Metadata);
        ArgumentNullException.ThrowIfNull(definition.Parameters.Resolve);
        return GameEventOwners.Own(owner, projectiles.Add(owner, id => effectId == id ? definition : null));
    }

    internal static Game.ProjectileSkillDefinition? Projectile(string? id, Player? player = null)
    {
        if (id is null || !projectiles.Any) return null;
        Game.ProjectileSkillDefinition? result = null;
        foreach (var lookup in player is null ? projectiles.All : projectiles.For(player))
            result = lookup(id) ?? result;
        return result;
    }

    internal static Entry? Find(Player player, string? effect)
    {
        if (effect is null || !handlers.Any) return null;
        Entry? result = null;
        foreach (var lookup in handlers.For(player)) result = lookup(effect) ?? result;
        return result;
    }

    internal static bool Has(Player player, string? effect) =>
        Find(player, effect) is not null || Projectile(effect, player) is not null;

    internal static bool GroundPlaceable(Player player, int effect) =>
        handlers.Any && Find(player, Game.SkillsFor(player).EffectId(effect))?.Handler.GroundPlaceable == true;

    internal static Game.SupportedGem Modify(Player player, ushort id, Game.SupportedGem gem)
    {
        if (!supports.Any || gem.Supports.Count == 0) return gem;
        foreach (var support in gem.Supports)
            foreach (var (owner, rule) in supports.Subscribers(player))
                GameEventOwners.Guard(owner, "SupportModifier", () =>
                {
                    var modified = rule(player, id, support, gem);
                    if (modified.Effect != gem.Effect) throw new InvalidOperationException("Cannot replace the skill effect.");
                    gem = modified;
                });
        return gem;
    }
}

public static partial class Game
{
    // Retain only registration numbers across frames. An unloaded handler cannot run on a delayed release.
    static bool RunModSkill(SkillExecution context, long registration)
    {
        var entry = SkillExecutionRegistry.Find(context.Player, SkillsFor(context.Player).EffectId(context.Skill.Effect));
        return entry?.Id == registration && entry.Invoke(context, entry.Handler.Execute);
    }

    static bool ScheduleModSkill(GemCastExecutionState state, long registration)
    {
        var player = state.Player;
        var skill = SupportedSkill(player, state.SkillId);
        var lifetime = CaptureGemSourceLifetimeLocked(player, state.SkillId, skill.Effect);
        bool Current() => state.Current() && player.ActionInterruptionGeneration == state.RecoveryGeneration
            && (state.Context.TriggeredCurrent?.Invoke() ?? true)
            && GemSourceLifetimeCurrentLocked(player, state.SkillId, skill.Effect, lifetime);
        if (!Current()) return false;
        var use = new SkillExecution(player, state.SkillId, skill, state.From, state.To, state.TargetId, state.Sequence,
            state.Context.TriggeredCurrent is null ? SkillDelivery.Direct : SkillDelivery.Trigger,
            player.Id, DamageMore: state.VaalUse?.PactDamageMore ?? 1) { CriticalRoll = state.CriticalRoll, Source = state.Source };
        if (state.Context.Immediate || state.Context.LocationInstant || SkillsFor(player).IsInstant(skill.Effect))
            return RunModSkill(use, registration);
        bool attack = SkillsFor(player).IsAttack(skill.Effect);
        double seconds = attack ? SupportedAttackSeconds(player, state.SkillId, state.Sequence)
            : (state.SpellCastMs ?? 0) / 1000d;
        double contact = attack ? GemAttackContactDelay(player, skill.Effect, seconds, out _, out _)
            : seconds * Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject);
        int repeats = attack ? AttackRepeats(player, state.SkillId) : SpellRepeats(player, state.SkillId, skill.Effect);
        var session = ProjectilesFor(player);
        double start = state.Context.SwingAt ?? AreaTime(player);
        for (int i = 0; i <= repeats; i++)
        {
            var release = use with { Repeat = i };
            bool Valid()
            {
                if (SkillExecutionRegistry.Find(player, SkillsFor(player).EffectId(skill.Effect))?.Id == registration
                    && GemSourceLifetimeCurrentLocked(player, state.SkillId, skill.Effect, lifetime)) return Current();
                state.Cast?.Finish(false, "unload");
                return false;
            }
            session.ScheduleDelivery(ProjectileRuntime.Time(start + contact + i * seconds), Valid,
                () => RunModSkill(release, registration), state.CriticalRoll);
        }
        return true;
    }

    sealed record ModChannel(int Generation, long Registration, SkillExecution Use);
    static readonly RuleTable<Player, ModChannel> ModChannels = new();

    static bool StartModChannel(GemCastExecutionState state, SkillExecutionRegistry.Entry entry)
    {
        var player = state.Player;
        var use = new SkillExecution(player, state.SkillId, SupportedSkill(player, state.SkillId), state.From,
            state.To, state.TargetId, state.Sequence, SkillDelivery.Direct, player.Id) { Source = state.Source };
        ModChannels.AddOrUpdate(player, new(state.ChannelGeneration!.Value, entry.Id, use));
        player.LockstepChannelAimPending = HeldLockstepAimedChannel(player);
        return entry.Invoke(use, entry.Handler.OnChannelStart);
    }

    static bool TickModChannel(Player player, int generation)
    {
        if (!ModChannels.TryGetValue(player, out var channel) || channel.Generation != generation) return false;
        var entry = SkillExecutionRegistry.Find(player, SkillsFor(player).EffectId(channel.Use.Skill.Effect));
        if (entry?.Id != channel.Registration)
        {
            AbortStartedChannel(player, generation, "unload");
            return true;
        }
        var handler = entry.Handler;
        var use = channel.Use with { Skill = SupportedSkill(player, channel.Use.SkillId) };
        if (use.Stage < handler.MaxStages) use = use with { Stage = use.Stage + 1 };
        ModChannels.AddOrUpdate(player, channel with { Use = use });
        if (!entry.Invoke(use, handler.OnChannelTick ?? handler.Execute)
            || use.Stage != channel.Use.Stage && !entry.Invoke(use, handler.OnChannelStage))
            AbortStartedChannel(player, generation, "aborted");
        return true;
    }

    static void FinishModChannel(Player player, int generation, bool release, string? reason = null)
    {
        FinishChannelSource(player, generation, release, reason);
        if (!ModChannels.TryGetValue(player, out var channel) || channel.Generation != generation) return;
        ModChannels.Remove(player);
        var entry = SkillExecutionRegistry.Find(player, SkillsFor(player).EffectId(channel.Use.Skill.Effect));
        if (entry?.Id == channel.Registration)
            entry.Invoke(channel.Use, release ? entry.Handler.OnChannelRelease : entry.Handler.OnChannelCancel);
    }
}

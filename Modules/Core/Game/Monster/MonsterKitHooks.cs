using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Module-agnostic extension hooks for monster kit construction, <c>EmptyAction*</c> combo bindings, clip-event
/// observation, and state-machine transitions (PR #1618 S6).
/// <para>
/// League and content modules register handlers via <c>context.Lifetime.Own(MonsterKitHooks.Add...(...))</c> so
/// registrations detach cleanly on module unload. Every hot-path query checks <c>IsEmpty</c> first for zero overhead
/// when no hooks are registered.
/// </para>
/// </summary>
public static class MonsterKitHooks
{
    /// <summary>Explicit clip-event → child-GE binding supplied by a module for an <c>EmptyAction*</c> parent
    /// (overrides or supplements S3 Tier-2 matching for ambiguous parents).</summary>
    public sealed record ComboEventBinding(
        string EventName,
        int ChildEffect,
        MonsterComboDispatch? DispatchOverride = null)
    {
        /// <summary>Additional effects fired by this occurrence, in order. Multiple bindings with
        /// the same name still select successive occurrences of an event.</summary>
        public IReadOnlyList<int> AlsoTrigger { get; init; } = [];
        public bool AreaHitsAllPlayers { get; init; }
    }

    /// <summary>Filter deciding whether <paramref name="effect"/> on <paramref name="variety"/> may enter a monster's
    /// top-level AI kit (<c>BossKits</c> or <c>MonsterKits</c>). Return <c>false</c> to suppress.</summary>
    public delegate bool EffectFilter(MonsterCatalog.Variety variety, int effect, string? effectId);

    /// <summary>Provider of explicit clip-event → child-GE bindings for a variety's <c>EmptyAction*</c> parent.</summary>
    public delegate IReadOnlyList<ComboEventBinding>? ComboBindingProvider(MonsterCatalog.Variety variety, int parentEffect);

    /// <summary>Observer notified when a monster clip event fires during an action (used by S3 combos and encounter
    /// modules needing synchronized VFX/state reactions).</summary>
    public delegate void ClipEventObserver(Player player, uint monsterId, SpawnedMonster monster, int parentEffect, string eventName, double now);

    /// <summary>Phase of a monster skill action for <see cref="ActionLifecycleObserver"/>.</summary>
    public enum ActionLifecyclePhase : byte { Started, Ended }

    /// <summary>Observer notified when a monster starts or completes a skill action (enables modules to drive
    /// skill-scoped <c>StateMachine</c> flags via <see cref="Game.SetMonsterStateAsync"/>).</summary>
    public delegate void ActionLifecycleObserver(Player player, uint monsterId, SpawnedMonster monster, int effect, ActionLifecyclePhase phase, double now);

    /// <summary>Resolver deciding a module owns a skill's contact: when it returns <c>true</c> the native swing lands
    /// nothing (no hit packet, damage, evasion roll or on-hit trigger) while the action still completes its normal
    /// cadence, and the module lands the hit on its own clock.</summary>
    public delegate bool ContactOwner(Player player, uint monsterId, SpawnedMonster monster, MonsterAttack attack);

    /// <summary>Provider of additional state-machine defaults/transitions for a variety (used by S5 and encounter
    /// modules).</summary>
    public delegate StateMachineData? StateTransitionProvider(MonsterCatalog.Variety variety, StateMachineData? current);

    /// <summary>Provider of a saved own kit's skills when its monster is restored (an instance reload): the kit its
    /// owner built at spawn for <paramref name="variety"/>, or <c>null</c> when this provider did not build one. The
    /// saved order, actor skill ids and continuation flags still come from the save; an entry is matched by effect.</summary>
    public delegate IReadOnlyList<MonsterKitSkill>? OwnedKitProvider(Player player, MonsterCatalog.Variety variety, byte level, IReadOnlyList<int> savedEffects);

    /// <summary>Context passed to <see cref="KitCustomizer"/> when a non-scripted monster's kit is built or refreshed.</summary>
    public readonly record struct KitCustomizeContext(
        Player Player,
        MonsterCatalog.Variety Variety,
        byte Level,
        MonsterRarity Rarity,
        bool Friendly,
        MonsterModEffects Modifiers);

    /// <summary>Customizes a non-scripted monster's autonomous AI kit (reordering, adding, removing, or modifying
    /// <see cref="MonsterKitSkill"/> entries) without marking the monster as scripted or disabling standard chase/attack AI.
    /// Return the input list unchanged (or <c>null</c>) to leave the kit untouched.</summary>
    public delegate IReadOnlyList<MonsterKitSkill>? KitCustomizer(KitCustomizeContext context, IReadOnlyList<MonsterKitSkill> kit);

    /// <summary>Context passed to <see cref="AttackOverride"/> when a monster skill's <see cref="MonsterKitSkill"/> is built.</summary>
    public readonly record struct AttackOverrideContext(
        Player Player,
        MonsterCatalog.Variety Variety,
        byte Level,
        MonsterRarity Rarity,
        bool Friendly,
        MonsterModEffects Modifiers);

    /// <summary>Transforms a built <see cref="MonsterKitSkill"/> for a specific <c>(VarietyId, Effect)</c> pair
    /// (custom poison/ailment chance and duration, cooldown, range, area radius, projectile metadata, custom <c>.act</c>
    /// <see cref="MonsterAttack.AnimationKey"/>, or opting out of stock <see cref="MonsterSkillUse"/> side effects such as
    /// Endurance Charges). Return the input skill unchanged (or <c>null</c>) to leave it untouched.</summary>
    public delegate MonsterKitSkill? AttackOverride(AttackOverrideContext context, MonsterKitSkill skill);

    sealed class AttackOverrideKeyComparer : IEqualityComparer<(string VarietyId, int Effect)>
    {
        public static readonly AttackOverrideKeyComparer Instance = new();
        public bool Equals((string VarietyId, int Effect) x, (string VarietyId, int Effect) y) =>
            x.Effect == y.Effect && string.Equals(x.VarietyId, y.VarietyId, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string VarietyId, int Effect) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.VarietyId), obj.Effect);
    }

    static readonly ImmutableDictionary<(string VarietyId, int Effect), ImmutableArray<AttackOverride>> EmptyAttackOverrides =
        ImmutableDictionary.Create<(string VarietyId, int Effect), ImmutableArray<AttackOverride>>(AttackOverrideKeyComparer.Instance);
    /// <summary>Observer notified when a breakable monster part accumulates damage.</summary>
    public delegate void MonsterPartDamagedObserver(Player player, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now);

    /// <summary>Observer notified when a breakable monster part crosses a stagger threshold.</summary>
    public delegate void MonsterPartStaggeredObserver(Player player, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now);

    /// <summary>Observer notified when a breakable monster part breaks or severs.</summary>
    public delegate void MonsterPartBrokenObserver(Player player, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now);

    static readonly Lock Gate = new();
    static ImmutableArray<EffectFilter> effectFilters = [];
    static ImmutableArray<ComboBindingProvider> comboProviders = [];
    static ImmutableArray<ClipEventObserver> clipObservers = [];
    static ImmutableArray<ActionLifecycleObserver> actionObservers = [];
    static ImmutableArray<ContactOwner> contactOwners = [];
    static ImmutableArray<StateTransitionProvider> stateProviders = [];
    static ImmutableArray<OwnedKitProvider> ownedKitProviders = [];
    // A kit build must see the same registrations for every slot, even during reload.
    sealed record KitHooks(ImmutableArray<KitCustomizer> Customizers,
        ImmutableDictionary<(string VarietyId, int Effect), ImmutableArray<AttackOverride>> Overrides);
    static KitHooks kitHooks = new([], EmptyAttackOverrides);
    sealed record PartObservers(
        ImmutableArray<MonsterPartDamagedObserver> Damaged,
        ImmutableArray<MonsterPartStaggeredObserver> Staggered,
        ImmutableArray<MonsterPartBrokenObserver> Broken);

    static PartObservers partObservers = new([], [], []);
    static PartObservers Parts => Volatile.Read(ref partObservers);
    static int effectFilterVersion;
    static int comboProviderVersion;

    public static bool HasEffectFilters => !effectFilters.IsEmpty;
    public static bool HasComboProviders => !comboProviders.IsEmpty;
    public static bool HasClipObservers => !clipObservers.IsEmpty;
    public static bool HasActionLifecycleObservers => !actionObservers.IsEmpty;
    public static bool HasContactOwners => !contactOwners.IsEmpty;
    public static bool HasStateProviders => !stateProviders.IsEmpty;
    public static bool HasOwnedKitProviders => !ownedKitProviders.IsEmpty;
    public static bool HasKitCustomizers => !Volatile.Read(ref kitHooks).Customizers.IsEmpty;
    public static bool HasAttackOverrides => !Volatile.Read(ref kitHooks).Overrides.IsEmpty;

    public static bool HasAttackOverride(string varietyId, int effect)
    {
        if (string.IsNullOrEmpty(varietyId)) return false;
        var map = Volatile.Read(ref kitHooks).Overrides;
        return !map.IsEmpty && map.ContainsKey((varietyId, effect));
    }
    public static bool HasPartDamagedObservers => !Parts.Damaged.IsEmpty;
    public static bool HasPartStaggeredObservers => !Parts.Staggered.IsEmpty;
    public static bool HasPartBrokenObservers => !Parts.Broken.IsEmpty;

    /// <summary>Monotonic version incremented whenever effect filters change (for cache-key invalidation).</summary>
    public static int EffectFilterVersion => Volatile.Read(ref effectFilterVersion);

    /// <summary>Monotonic version incremented whenever combo binding providers change (for cache-key invalidation).</summary>
    public static int ComboProviderVersion => Volatile.Read(ref comboProviderVersion);

    // Equal delegates may be registered more than once, even across Clear and reload.
    static T Registration<T>(T hook) where T : Delegate => (T)hook.Clone();

    public static IDisposable AddEffectFilter(EffectFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        filter = Registration(filter);
        lock (Gate)
        {
            effectFilters = effectFilters.Add(filter);
            Interlocked.Increment(ref effectFilterVersion);
        }
        return new Token(() =>
        {
            lock (Gate)
            {
                var updated = effectFilters.Remove(filter, ReferenceEqualityComparer.Instance);
                if (updated == effectFilters) return;
                effectFilters = updated;
                Interlocked.Increment(ref effectFilterVersion);
            }
        });
    }

    public static IDisposable AddComboBindings(ComboBindingProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        provider = Registration(provider);
        lock (Gate)
        {
            comboProviders = comboProviders.Add(provider);
            Interlocked.Increment(ref comboProviderVersion);
        }
        return new Token(() =>
        {
            lock (Gate)
            {
                var updated = comboProviders.Remove(provider, ReferenceEqualityComparer.Instance);
                if (updated == comboProviders) return;
                comboProviders = updated;
                Interlocked.Increment(ref comboProviderVersion);
            }
        });
    }

    public static IDisposable AddClipEventObserver(ClipEventObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        observer = Registration(observer);
        lock (Gate) clipObservers = clipObservers.Add(observer);
        return new Token(() => { lock (Gate) clipObservers = clipObservers.Remove(observer, ReferenceEqualityComparer.Instance); });
    }

    public static IDisposable AddActionLifecycleObserver(ActionLifecycleObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        observer = Registration(observer);
        lock (Gate) actionObservers = actionObservers.Add(observer);
        return new Token(() => { lock (Gate) actionObservers = actionObservers.Remove(observer, ReferenceEqualityComparer.Instance); });
    }

    public static IDisposable AddContactOwner(ContactOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        owner = Registration(owner);
        lock (Gate) contactOwners = contactOwners.Add(owner);
        return new Token(() => { lock (Gate) contactOwners = contactOwners.Remove(owner, ReferenceEqualityComparer.Instance); });
    }

    public static IDisposable AddStateTransitions(StateTransitionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        provider = Registration(provider);
        lock (Gate) stateProviders = stateProviders.Add(provider);
        return new Token(() => { lock (Gate) stateProviders = stateProviders.Remove(provider, ReferenceEqualityComparer.Instance); });
    }

    public static IDisposable AddOwnedKitProvider(OwnedKitProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        provider = Registration(provider);
        lock (Gate) ownedKitProviders = ownedKitProviders.Add(provider);
        return new Token(() => { lock (Gate) ownedKitProviders = ownedKitProviders.Remove(provider, ReferenceEqualityComparer.Instance); });
    }

    /// <summary>Registers a non-scripted kit customizer that runs after stock <c>BossKits</c>/<c>MonsterKits</c>
    /// construction without marking the monster as scripted.</summary>
    public static IDisposable AddKitCustomizer(KitCustomizer customizer)
    {
        ArgumentNullException.ThrowIfNull(customizer);
        customizer = Registration(customizer);
        lock (Gate) Volatile.Write(ref kitHooks, kitHooks with { Customizers = kitHooks.Customizers.Add(customizer) });
        return new Token(() =>
        {
            lock (Gate) Volatile.Write(ref kitHooks, kitHooks with { Customizers = kitHooks.Customizers.Remove(customizer, ReferenceEqualityComparer.Instance) });
        });
    }

    /// <summary>Registers a per-<c>(VarietyId, Effect)</c> <see cref="MonsterKitSkill"/>/<see cref="MonsterAttack"/>
    /// override. Multiple registrations for the same key compose in registration order.</summary>
    public static IDisposable AddAttackOverride(string varietyId, int effect, AttackOverride transform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(varietyId);
        ArgumentNullException.ThrowIfNull(transform);
        transform = Registration(transform);
        var key = (varietyId, effect);
        lock (Gate)
        {
            var current = kitHooks.Overrides;
            var list = current.TryGetValue(key, out var existing) ? existing.Add(transform) : [transform];
            Volatile.Write(ref kitHooks, kitHooks with { Overrides = current.SetItem(key, list) });
        }
        return new Token(() =>
        {
            lock (Gate)
            {
                var current = kitHooks.Overrides;
                if (!current.TryGetValue(key, out var existing)) return;
                var updated = existing.Remove(transform, ReferenceEqualityComparer.Instance);
                Volatile.Write(ref kitHooks, kitHooks with { Overrides = updated.IsEmpty ? current.Remove(key) : current.SetItem(key, updated) });
            }
        });
    }

    public static IDisposable AddPartDamagedObserver(MonsterPartDamagedObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        // A token owns one registration, even if the same delegate registers again after Clear.
        MonsterPartDamagedObserver entry = (p, id, m, hit, now) => observer(p, id, m, hit, now);
        lock (Gate) Volatile.Write(ref partObservers, partObservers with { Damaged = partObservers.Damaged.Add(entry) });
        return new Token(() =>
        {
            lock (Gate) Volatile.Write(ref partObservers, partObservers with { Damaged = partObservers.Damaged.Remove(entry) });
        });
    }

    public static IDisposable AddPartStaggeredObserver(MonsterPartStaggeredObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        // A token owns one registration, even if the same delegate registers again after Clear.
        MonsterPartStaggeredObserver entry = (p, id, m, hit, now) => observer(p, id, m, hit, now);
        lock (Gate) Volatile.Write(ref partObservers, partObservers with { Staggered = partObservers.Staggered.Add(entry) });
        return new Token(() =>
        {
            lock (Gate) Volatile.Write(ref partObservers, partObservers with { Staggered = partObservers.Staggered.Remove(entry) });
        });
    }

    public static IDisposable AddPartBrokenObserver(MonsterPartBrokenObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        // A token owns one registration, even if the same delegate registers again after Clear.
        MonsterPartBrokenObserver entry = (p, id, m, hit, now) => observer(p, id, m, hit, now);
        lock (Gate) Volatile.Write(ref partObservers, partObservers with { Broken = partObservers.Broken.Add(entry) });
        return new Token(() =>
        {
            lock (Gate) Volatile.Write(ref partObservers, partObservers with { Broken = partObservers.Broken.Remove(entry) });
        });
    }

    /// <summary>The first registered provider's kit for a restored own kit, or <c>null</c> when none answers.</summary>
    public static IReadOnlyList<MonsterKitSkill>? OwnedKit(Player player, MonsterCatalog.Variety variety, byte level, IReadOnlyList<int> savedEffects)
    {
        var list = ownedKitProviders;
        for (int i = 0; i < list.Length; i++)
            if (list[i](player, variety, level, savedEffects) is { Count: > 0 } kit) return kit;
        return null;
    }

    /// <summary>Returns false if any registered effect filter rejects <paramref name="effect"/> for
    /// <paramref name="variety"/>. Zero allocations; immediate true when no filters are registered.</summary>
    public static bool AllowEffect(MonsterCatalog.Variety variety, int effect, string? effectId)
    {
        var list = effectFilters;
        for (int i = 0; i < list.Length; i++)
            if (!list[i](variety, effect, effectId)) return false;
        return true;
    }

    /// <summary>Collects any module-supplied clip-event → child-GE bindings for <paramref name="parentEffect"/>.</summary>
    public static IReadOnlyList<ComboEventBinding> ExtraComboBindings(MonsterCatalog.Variety variety, int parentEffect)
    {
        var list = comboProviders;
        if (list.IsEmpty) return [];
        List<ComboEventBinding>? combined = null;
        for (int i = 0; i < list.Length; i++)
            if (list[i](variety, parentEffect) is { Count: > 0 } entries)
                (combined ??= []).AddRange(entries);
        return combined is not null ? combined : [];
    }

    /// <summary>Notifies registered clip-event observers (called on the area's frame/action driver).</summary>
    public static void NotifyClipEvent(Player player, uint monsterId, SpawnedMonster monster, int parentEffect, string eventName, double now)
    {
        var list = clipObservers;
        for (int i = 0; i < list.Length; i++)
            list[i](player, monsterId, monster, parentEffect, eventName, now);
    }

    /// <summary>Notifies registered action-lifecycle observers when a monster skill starts or ends.</summary>
    public static void NotifyActionLifecycle(Player player, uint monsterId, SpawnedMonster monster, int effect, ActionLifecyclePhase phase, double now)
    {
        var list = actionObservers;
        for (int i = 0; i < list.Length; i++)
            list[i](player, monsterId, monster, effect, phase, now);
    }

    /// <summary>Whether a module owns this swing's contact and lands it instead of the native contact.</summary>
    public static bool OwnsContact(Player player, uint monsterId, SpawnedMonster monster, MonsterAttack attack)
    {
        var list = contactOwners;
        for (int i = 0; i < list.Length; i++)
            if (list[i](player, monsterId, monster, attack)) return true;
        return false;
    }

    /// <summary>Applies registered state-transition providers in registration order.</summary>
    public static StateMachineData? ApplyStateTransitions(MonsterCatalog.Variety variety, StateMachineData? current)
    {
        var list = stateProviders;
        for (int i = 0; i < list.Length; i++)
            if (list[i](variety, current) is { } next) current = next;
        return current;
    }

    static readonly ConditionalWeakTable<object, object?> LoggedHookFailures = [];

    static void LogHookFailureOnce(object hookKey, string message)
    {
        if (ServerTrace.Ai || LoggedHookFailures.TryAdd(hookKey, null))
            Console.WriteLine(message);
    }

    /// <summary>Applies per-skill attack overrides followed by registered <see cref="KitCustomizer"/> delegates to a
    /// non-scripted monster's kit, normalizing actor <see cref="MonsterAttack.SkillId"/> slots when the kit changes.
    /// Returns the original <paramref name="kit"/> reference when nothing changed.</summary>
    public static IReadOnlyList<MonsterKitSkill> CustomizeKit(KitCustomizeContext context, IReadOnlyList<MonsterKitSkill> kit) =>
        CustomizeKit(context, kit, hasStageSkill: false);

    internal static IReadOnlyList<MonsterKitSkill> CustomizeKit(KitCustomizeContext context,
        IReadOnlyList<MonsterKitSkill> kit, bool hasStageSkill, IReadOnlyList<GrantedSkill>? tormentGrants = null)
    {
        ArgumentNullException.ThrowIfNull(kit);
        var hooks = Volatile.Read(ref kitHooks);
        var overrides = hooks.Overrides;
        var customizers = hooks.Customizers;
        if (overrides.IsEmpty && customizers.IsEmpty) return kit;

        IReadOnlyList<MonsterKitSkill> current = kit;

        if (!overrides.IsEmpty && context.Variety is { } variety && !string.IsNullOrEmpty(variety.Id))
        {
            var overrideCtx = new AttackOverrideContext(context.Player, context.Variety, context.Level,
                context.Rarity, context.Friendly, context.Modifiers);
            for (int i = 0; i < current.Count; i++)
            {
                if (current[i] is not { } entry || !overrides.TryGetValue((variety.Id, entry.Effect), out var list)) continue;
                foreach (var hook in list)
                {
                    try
                    {
                        var input = HookInput(current[i]);
                        if (hook(overrideCtx, input) is not { } next || ReferenceEquals(next, input)) continue;
                        var candidate = current.ToArray();
                        candidate[i] = next;
                        current = Normalize(candidate);
                    }
                    catch (Exception ex)
                    {
                        LogHookFailureOnce(hook, $"[monster-kit] AttackOverride failed for '{context.Variety.Id}' effect {entry.Effect}: {ex.GetType().FullName}");
                    }
                }
            }
        }

        for (int i = 0; i < customizers.Length; i++)
        {
            var hook = customizers[i];
            try
            {
                var view = Array.AsReadOnly(current.Select(HookInput).ToArray());
                if (hook(context, view) is { } next && !ReferenceEquals(next, view))
                    current = Normalize(next);
            }
            catch (Exception ex)
            {
                string varietyId = context.Variety?.Id ?? "<unknown>";
                LogHookFailureOnce(hook, $"[monster-kit] KitCustomizer failed for '{varietyId}': {ex.GetType().FullName}");
            }
        }

        return current;

        IReadOnlyList<MonsterKitSkill> Normalize(IReadOnlyList<MonsterKitSkill> replacement)
        {
            var normalized = NormalizeKitSkillIds(replacement);
            if (normalized.Count == 0)
            {
                if (current.Count > 0)
                    throw new ArgumentException("KitCustomizer cannot return an empty kit for a monster with skills.");
                return current;
            }
            ReadOnlySpan<ushort> reserved = (context.Player.Layout.Id, context.Variety?.Id) switch
            {
                (Yugul.Area, Yugul.Boss) => [Yugul.HideSkill, Yugul.LeapBehindSkill],
                (SolarisLunaris.Area, SolarisLunaris.Sun) => [SolarisLunaris.TransformSkill,
                    SolarisLunaris.DodgeLeftSkill, SolarisLunaris.DodgeRightSkill, SolarisLunaris.DodgeBackSkill,
                    SolarisLunaris.BackflipSkill, SolarisLunaris.SkyBeamSkill],
                (SolarisLunaris.Area, SolarisLunaris.Moon) => [SolarisLunaris.TransformSkill,
                    SolarisLunaris.DodgeLeftSkill, SolarisLunaris.DodgeRightSkill, SolarisLunaris.CycloneSkill],
                _ => [],
            };
            int childSlots = byte.MaxValue - normalized.Count - reserved.Length - (hasStageSkill ? 1 : 0);
            if (childSlots < 0)
                throw new ArgumentException("Monster kit leaves no room for required actor skills.");
            var catalog = Game.SkillsFor(context.Player);
            var missing = tormentGrants?.Select(g => g.EffectsPerLevelRow).ToHashSet();
            Dictionary<ushort, int>? children = null;
            foreach (var slot in normalized)
            {
                RequireGrant(slot.Attack.SkillId, slot.Effect);
                if (slot.Attack.ComboSteps is not { } steps) continue;
                if (slot.Attack.Effect == MonsterCombos.VaganLeapParent && slot.Attack.ComboControls is { } controls
                    && controls.Any(c => c.Kind == "leave_ground") && !controls.Any(c => c.Kind == "hit_ground"))
                    throw new ArgumentException("A leap requires a landing control.");
                foreach (var step in steps)
                {
                    if (step.Dispatch != MonsterComboDispatch.TriggeredAction) continue;
                    ushort id = step.ChildAttack.SkillId;
                    if (id < MonsterCombos.ChildSkillIdBase)
                        throw new ArgumentException($"Triggered skill {id} must use a child slot.");
                    if (reserved.Contains(id))
                        throw new ArgumentException($"Triggered skill {id} conflicts with an encounter skill.");
                    if (!(children ??= []).TryAdd(id, step.ChildEffect))
                    {
                        if (children[id] != step.ChildEffect)
                            throw new ArgumentException($"Conflicting effects for triggered skill {id}.");
                        continue;
                    }
                    if (children.Count > childSlots)
                        throw new ArgumentException("Monster kit and triggered skills exceed the actor skill limit.");
                    RequireGrant(id, step.ChildEffect);
                }
            }

            if ((missing?.Count ?? 0) > childSlots - (children?.Count ?? 0))
                throw new ArgumentException("Monster kit leaves no room for Torment grants.");
            return normalized;

            void RequireGrant(ushort id, int effect)
            {
                if (catalog.FindByRow(id, effect, catalog.MaxLevelAt(effect, context.Level)) is not { } grant)
                    throw new ArgumentException($"No actor grant for monster effect {effect}.");
                missing?.Remove(grant.EffectsPerLevelRow);
            }
        }
    }

    /// <summary>Ensures every entry in a customized kit has its slot-aligned actor <see cref="MonsterAttack.SkillId"/>
    /// (<c>0x4000 + slot</c>), matching <c>BossKits.SkillsOf</c> and <c>MonsterKits.SkillsForOrdinary</c>.</summary>
    public static IReadOnlyList<MonsterKitSkill> NormalizeKitSkillIds(IReadOnlyList<MonsterKitSkill> kit)
    {
        ArgumentNullException.ThrowIfNull(kit);
        int count = kit.Count;
        if (count == 0) return Array.Empty<MonsterKitSkill>();
        const int maxSlots = byte.MaxValue;
        if (count > maxSlots)
            throw new ArgumentException($"Monster kit exceeds maximum of {maxSlots} actor skill slots.", nameof(kit));

        // A read-only view may still wrap a mutable list owned by the caller.
        var normalized = new MonsterKitSkill[count];
        for (int i = 0; i < normalized.Length; i++)
            normalized[i] = SnapshotSkill(kit[i], i);
        return Array.AsReadOnly(normalized);
    }

    // Even an accepted kit contains writable summon alternatives. Never lend them to a callback.
    static MonsterKitSkill HookInput(MonsterKitSkill skill) =>
        skill with { Attack = SnapshotAttack(skill.Attack, skill.Attack.SkillId) };

    static bool Blank(string? value) => value is not null && string.IsNullOrWhiteSpace(value);
    static bool ValidMagnitude(double value) => value is >= 0 and <= 10000;
    static bool ValidDuration(double value) => value is >= 0 and <= 86400;
    static bool ValidPoint(ContactPoint? point) => point is not { } p
        || ValidMagnitude(Math.Abs(p.X)) && ValidMagnitude(Math.Abs(p.Y)) && ValidMagnitude(Math.Abs(p.Z));

    static void ValidateStrike(MonsterDelayedStrike? strike)
    {
        if (strike is null) return;
        if (Blank(strike.MarkerArt) || Blank(strike.ImpactArt) || !ValidDuration(strike.Seconds) || !ValidDuration(strike.ImpactSeconds)
            || strike.ImpactArt is not null && strike.ImpactSeconds == 0
            || !ValidDuration(strike.PulseSeconds) || strike.PulseSeconds is > 0 and < .001
            || !ValidMagnitude(strike.PulseRadius) || !ValidMagnitude(strike.TargetRadius))
            throw new ArgumentException("Invalid monster strike art, timing or radius.", nameof(strike));
    }

    static MonsterKitSkill SnapshotSkill(MonsterKitSkill skill, int slot)
    {
        string prefix = $"Kit entry at slot {slot}";
        if (skill?.Attack is not { } attack)
            throw new ArgumentException($"{prefix} requires a non-null skill and attack.", nameof(skill));
        if (!ValidMagnitude(skill.MinRange))
            throw new ArgumentOutOfRangeException(nameof(skill), "Invalid minimum skill range.");
        double cooldownSeconds = skill.CooldownSeconds;
        if (!ValidDuration(cooldownSeconds))
            throw new ArgumentOutOfRangeException(nameof(cooldownSeconds), $"{prefix} CooldownSeconds must be finite and in [0, 86400].");

        return skill with { Attack = SnapshotAttack(attack, (ushort)(0x4000 + slot)) };
    }

    static MonsterAttack SnapshotAttack(MonsterAttack attack, ushort? parentId)
    {
        ArgumentNullException.ThrowIfNull(attack);
        if (!double.IsFinite(attack.Seconds) || attack.Seconds < 0.001 || attack.Seconds > 3600)
            throw new ArgumentOutOfRangeException(nameof(attack), "Attack.Seconds must be finite and in [0.001, 3600].");
        if (!ValidMagnitude(attack.Range))
            throw new ArgumentOutOfRangeException(nameof(attack), "Attack.Range must be finite and in [0, 10000].");
        if (!ValidMagnitude(attack.AreaRadius))
            throw new ArgumentOutOfRangeException(nameof(attack), "Attack.AreaRadius must be finite and in [0, 10000].");

        static bool ValidFraction(double value) => value is >= 0 and <= 1;

        static bool ValidDamage(GameServer.Core.World.DamagePacket? damage) =>
            damage is { MinTotal: >= 0 and <= int.MaxValue, MaxTotal: >= 0 and <= int.MaxValue };

        static bool ValidPercent(int value) => value is >= -10000 and <= 10000;

        var ailments = attack.Ailments;
        if (ailments.ColdThreshold is not (>= 0 and <= uint.MaxValue)
            || !ValidPercent(ailments.IgniteDurationPlusPct) || !ValidPercent(ailments.FreezeDurationPlusPct)
            || !ValidPercent(ailments.ChillDurationPlusPct) || !ValidPercent(ailments.ShockDurationPlusPct)
            || !ValidPercent(ailments.ShockDurationFinalPct))
            throw new ArgumentException("Invalid monster ailment threshold or duration.", nameof(attack));
        if (!ValidPercent(attack.FrenzyAttackSpeedPerCharge) || !ValidPercent(attack.FrenzyPhysicalDamagePerCharge)
            || !ValidPercent(attack.DamageMoreAtAreaCentre) || !ValidPercent(attack.DamageMoreVsBurning)
            || !ValidPercent(attack.ProjectileFormCriticalIncreasePct)
            || !ValidPercent(attack.StunThresholdReductionPct))
            throw new ArgumentException("Invalid monster speed or damage modifier.", nameof(attack));
        if (!ValidDamage(attack.Damage) || !ValidDuration(attack.CooldownSeconds) || !ValidDuration(attack.PoisonSeconds)
            || !ValidMagnitude(Math.Abs(attack.StunDurationIncrease)) || !ValidMagnitude(attack.AftershockDamageFactor)
            || !ValidMagnitude(attack.AftershockAilmentFactor) || !ValidMagnitude(attack.AftershockRadius)
            || attack.AftershockRadius is < 0 or > 10000
            || attack.Hits is < 1 or > 255 || attack.LaunchFrames is < 0 or > 2_592_000
            || attack.ArcMinionChainRange is < 0 or > 10000
            || attack.KnockbackDirection is { } dir && (!ValidMagnitude(Math.Abs(dir.X)) || !ValidMagnitude(Math.Abs(dir.Y)))
            || attack.CorruptedBlood is { } blood && (!ValidDuration(blood.Seconds) || blood.Stacks is < 1 or > 255)
            || attack.OnlyDamageType is { } onlyType && !Enum.IsDefined(onlyType))
            throw new ArgumentException("Invalid monster hit payload.", nameof(attack));
        if (Blank(attack.AnimationKey) || attack.Release is { } release
            && (string.IsNullOrWhiteSpace(release.Clip) || !ValidFraction(release.Fraction) || !ValidPoint(release.Point)))
            throw new ArgumentException("Invalid monster release.", nameof(attack));
        ValidateStrike(attack.Strike);
        ValidateStrike(attack.Aftershock);
        if (attack.Ground is { } patch && (string.IsNullOrWhiteSpace(patch.Type) || !ValidMagnitude(patch.Radius) || patch.Radius == 0
            || !ValidDuration(patch.Seconds) || patch.Seconds == 0 || patch.Stats is null))
            throw new ArgumentException("Invalid monster ground type, radius or lifetime.", nameof(attack));
        if (attack.Use is { } action && (!ValidDuration(action.Seconds) || !ValidDuration(action.PulseSeconds)
            || !ValidMagnitude(action.MinRange) || !ValidMagnitude(action.Radius) || !ValidMagnitude(action.Reach)
            || action.Corpses is < 0 or > 255 || action.Pulses is < 0 or > 255
            || action.RallyCount is < 0 or > 255 || action.SelfEnduranceCharges is < 0 or > 255
            || action.Stats is null || !Enum.IsDefined(action.Shape)
            || action.BuffRow != 0 && BuffRows.Of(action.BuffRow) is null
            || action.RallyCharge is { } rallyCharge && !Enum.IsDefined(rallyCharge)))
            throw new ArgumentException("Invalid monster skill use.", nameof(attack));
        if (attack.Projectile is { } shot && (string.IsNullOrWhiteSpace(shot.Metadata)
            || Blank(shot.AnimationKey) || Blank(shot.FallbackAnimationKey) || Blank(shot.LandingArt)
            || shot.Speed is <= 0 or > 10000 || shot.Count is < 1 or > 255
            || !ValidMagnitude(shot.CollisionRadius) || !ValidMagnitude(shot.AreaRadius) || shot.MinimumRange is < 0 or > 10000
            || shot.SpreadRadius is < 0 or > 10000 || shot.SpreadRadians is not (>= 0 and <= Math.Tau)
            || shot.SpiralTimeMs is < 0 or > 86_400_000 || shot.SpiralAngle is < -36000 or > 36000
            || shot.SpiralStartAngle is < -36000 or > 36000))
            throw new ArgumentException("Invalid monster projectile.", nameof(attack));
        if (attack.Storm is { } storm && (storm.CascadeCount is < 0 or > SkillCatalog.StormInfo.MaxFalls
            || storm.DelayMs is < 0 or > 86_400_000 || storm.DurationMs is < 0 or > 86_400_000
            || storm.CascadeCount == 0 && (storm.DelayMs == 0 || storm.DurationMs == 0)
            || !ValidMagnitude(storm.Radius) || !ValidMagnitude(storm.ImpactRadius) || !ValidDamage(storm.Damage)
            || !ValidMagnitude(storm.FirstDamageFactor) || !ValidMagnitude(storm.FirstAreaFactor) || !ValidMagnitude(storm.FirstPlacementFactor)))
            throw new ArgumentException("Invalid monster storm.", nameof(attack));
        if (parentId is null && attack.Trap is not null)
            throw new ArgumentException("Nested monster traps are not supported.", nameof(attack));

        // The timeline dispatches children directly, never another combo.
        if (parentId is null && attack.ComboSteps is { Count: > 0 })
            throw new ArgumentException("Nested monster combos are not supported.", nameof(attack));

        static IReadOnlyList<T>? Timeline<T>(IReadOnlyList<T>? source, Func<T, T> snapshot)
        {
            if (source is null) return null;
            int count = source.Count;
            if (count > 1024) throw new ArgumentException("Monster combo timeline is too long.");
            var copy = ImmutableArray.CreateBuilder<T>(count);
            for (int i = 0; i < count; i++) copy.Add(snapshot(source[i]));
            return copy.MoveToImmutable();
        }

        static IReadOnlyDictionary<uint, int> SnapshotStats(IReadOnlyDictionary<uint, int> stats) =>
            SpawnedMonster.SnapshotTemporaryStats(stats, 1024);

        static IReadOnlyList<MonsterDebuffSpec> Snapshot(IReadOnlyList<MonsterDebuffSpec> specs)
        {
            ArgumentNullException.ThrowIfNull(specs);
            int count = specs.Count;
            if (count > 255) throw new ArgumentException("Too many monster debuffs.", nameof(specs));
            if (count == 0) return [];
            var copy = ImmutableArray.CreateBuilder<MonsterDebuffSpec>(count);
            for (int i = 0; i < count; i++)
            {
                var spec = specs[i];
                if (spec?.Stats is null)
                    throw new ArgumentException("Debuffs require a non-null entry and stats.", nameof(specs));
                if (spec.Row != 0 && BuffRows.Of(spec.Row) is null)
                    throw new ArgumentException($"Unknown monster debuff row {spec.Row}.", nameof(specs));
                if (!ValidDuration(spec.Seconds) || spec.Seconds == 0)
                    throw new ArgumentOutOfRangeException(nameof(specs), "Debuff duration must be finite and in (0, 86400] seconds.");
                copy.Add(spec with { Stats = SnapshotStats(spec.Stats) });
            }
            return copy.MoveToImmutable();
        }

        return attack with
        {
            SkillId = parentId ?? attack.SkillId,
            Summon = attack.Summon is { } summon ? SnapshotSummon(summon) : null,
            Trap = attack.Trap is { } trap ? SnapshotAttack(trap, null) : null,
            Debuffs = Snapshot(attack.Debuffs),
            HitDebuffs = Snapshot(attack.HitDebuffs),
            Use = attack.Use is { } use ? use with { Stats = SnapshotStats(use.Stats) } : null,
            Ground = attack.Ground is { } ground ? ground with { Stats = SnapshotStats(ground.Stats) } : null,
            ComboSteps = parentId is null ? null : Timeline(attack.ComboSteps, static step =>
            {
                if (step is null || !Enum.IsDefined(step.Dispatch) || string.IsNullOrWhiteSpace(step.EventName)
                    || step.Ms is < 0 or > 86_400_000 || !ValidFraction(step.Fraction) || !ValidPoint(step.Point))
                    throw new ArgumentException("Invalid monster combo step.");
                return step with { ChildAttack = SnapshotAttack(step.ChildAttack, null) };
            }),
            ComboControls = Timeline(attack.ComboControls, static control =>
            {
                if (control is null || string.IsNullOrWhiteSpace(control.Kind)
                    || control.Ms is < 0 or > 86_400_000 || control.EndMs is < 0 or > 86_400_000
                    || !ValidFraction(control.Fraction) || !ValidPoint(control.Point)
                    || control.EndFraction is { } end && !ValidFraction(end))
                    throw new ArgumentException("Invalid monster combo control.");
                return control;
            }),
        };
    }

    static SkillCatalog.MonsterSummonInfo SnapshotSummon(SkillCatalog.MonsterSummonInfo summon)
    {
        if (summon.Count is < 1 or > Game.MaxMonsterSummonsPerCast)
            throw new ArgumentOutOfRangeException(nameof(summon), "Invalid monster summon count.");
        // Permanent minions use the catalog's positive-infinity lifetime.
        if (!ValidMagnitude(Math.Abs(summon.Offset)) || !ValidDuration(summon.CastSeconds) || !ValidDuration(summon.CooldownSeconds)
            || !double.IsPositiveInfinity(summon.Lifetime) && !ValidDuration(summon.Lifetime)
            || summon.Limit is < 0 or > 10000 || summon.PlacementRadiusPercent is < -100 or > 10000
            || summon.ParentActivationRange is < 0 or > 10000)
            throw new ArgumentException("Invalid monster summon timing, placement or limit.", nameof(summon));
        if (summon.Groups is not { } groups) return summon;

        int remaining = summon.Count;
        var copy = ImmutableArray.CreateBuilder<SkillCatalog.SummonGroup>();
        foreach (var group in groups)
        {
            if (group is not { Count: > 0, Varieties.Length: > 0 and <= 1024 } || group.Count > remaining)
                throw new ArgumentException("Invalid monster summon group.", nameof(summon));
            remaining -= group.Count;
            copy.Add(group with { Varieties = [.. group.Varieties] });
        }
        if (remaining != 0)
            throw new ArgumentException("Summon groups must match the summon count.", nameof(summon));
        return summon with { Groups = copy.ToImmutable() };
    }

    /// <summary>Notifies registered part-damaged observers; isolates per-observer exceptions.</summary>
    public static void NotifyPartDamaged(Player player, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now) =>
        NotifyPartDamaged(() => player, monsterId, monster, hit, now);

    internal static void NotifyPartDamaged(Func<Player?> resolve, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now)
    {
        var list = Parts.Damaged;
        for (int i = 0; i < list.Length; i++)
        {
            if (resolve() is not { } player) return;
            try { list[i](player, monsterId, monster, hit, now); }
            catch (Exception ex) { if (ServerTrace.Combat) Console.WriteLine($"[gateway] MonsterPartDamagedObserver failed for 0x{monsterId:x}/{hit.PartId}: {ex.Message}"); }
        }
    }

    /// <summary>Notifies registered part-staggered observers; isolates per-observer exceptions.</summary>
    public static void NotifyPartStaggered(Player player, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now) =>
        NotifyPartStaggered(() => player, monsterId, monster, hit, now);

    internal static void NotifyPartStaggered(Func<Player?> resolve, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now)
    {
        var list = Parts.Staggered;
        for (int i = 0; i < list.Length; i++)
        {
            if (resolve() is not { } player) return;
            try { list[i](player, monsterId, monster, hit, now); }
            catch (Exception ex) { if (ServerTrace.Combat) Console.WriteLine($"[gateway] MonsterPartStaggeredObserver failed for 0x{monsterId:x}/{hit.PartId}: {ex.Message}"); }
        }
    }

    /// <summary>Notifies registered part-broken observers; isolates per-observer exceptions.</summary>
    public static void NotifyPartBroken(Player player, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now) =>
        NotifyPartBroken(() => player, monsterId, monster, hit, now);

    internal static void NotifyPartBroken(Func<Player?> resolve, uint monsterId, SpawnedMonster monster, MonsterPartHitResult hit, double now)
    {
        var list = Parts.Broken;
        for (int i = 0; i < list.Length; i++)
        {
            if (resolve() is not { } player) return;
            try { list[i](player, monsterId, monster, hit, now); }
            catch (Exception ex) { if (ServerTrace.Combat) Console.WriteLine($"[gateway] MonsterPartBrokenObserver failed for 0x{monsterId:x}/{hit.PartId}: {ex.Message}"); }
        }
    }

    /// <summary>Clears all registered hooks when the Game module unloads.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            effectFilters = [];
            comboProviders = [];
            clipObservers = [];
            actionObservers = [];
            contactOwners = [];
            stateProviders = [];
            ownedKitProviders = [];
            LoggedHookFailures.Clear();
            Volatile.Write(ref kitHooks, new([], EmptyAttackOverrides));
            Volatile.Write(ref partObservers, new([], [], []));
            Interlocked.Increment(ref effectFilterVersion);
            Interlocked.Increment(ref comboProviderVersion);
        }
    }

    sealed class Token(Action remove) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) remove();
        }
    }
}

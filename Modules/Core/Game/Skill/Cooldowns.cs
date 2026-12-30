using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    const int BlinkCooldownGroup = 9;
    const int GuardCooldownGroup = 10;
    const int MineDetonationCooldownGroup = 36; // GrantedEffectsPerLevel CooldownGroup of DetonateMines and GemDetonateMines
    const int GuardCooldownKey = -1 - GuardCooldownGroup;
    const int CanonicalActiveSkillKeyBase = 1_000_000;

    sealed record CanonicalCooldownTable(object Effects, object Active, Dictionary<int, int> BaseByEffect);
    static CanonicalCooldownTable? CanonicalCooldownCache;

    static int BaseActiveSkillOfEffect(int effect)
    {
        if (effect < 0) return -1;
        var effects = ClientTables.TableOrNull("GrantedEffects");
        var active = ClientTables.TableOrNull("ActiveSkills");
        if (effects is null || active is null) return -1;
        var current = Volatile.Read(ref CanonicalCooldownCache);
        if (current is null || !ReferenceEquals(current.Effects, effects) || !ReferenceEquals(current.Active, active))
        {
            int[] transfigure = new int[active.Count];
            int idx = 0;
            foreach (var row in active)
                transfigure[idx++] = row.IntOrNull("TransfigureBase") ?? -1;
            var map = new Dictionary<int, int>(effects.Count);
            int effectRow = 0;
            foreach (var row in effects)
            {
                if (row.IntOrNull("ActiveSkill") is int a && a >= 0 && a < transfigure.Length)
                {
                    int b = transfigure[a];
                    map[effectRow] = b >= 0 && b < transfigure.Length ? b : a;
                }
                effectRow++;
            }
            current = new(effects, active, map);
            Volatile.Write(ref CanonicalCooldownCache, current);
        }
        return current.BaseByEffect.GetValueOrDefault(effect, -1);
    }

    // GEPL CooldownGroups shared across normal, transfigured, Trarthan, and triggered variants of the same skill
    // regardless of skill/trigger type (notably Ice Nova 16, Rain of Arrows 17, Toxic Rain 21, plus Mirror/Blink Arrow,
    // Bodyswap, Marks, Hydrosphere, and Loyalty/Ancestral Spirit triggers).
    static bool IsCrossTypeSharedCooldownGroup(int group) => group is
        13 or 14 or 15 or 16 or 17 or 18 or 19 or 20 or 21 or 22 or 24;

    static int CanonicalActiveSkillKey(int baseActiveSkill, int group) =>
        CanonicalActiveSkillKeyBase + (group == 36 ? baseActiveSkill : baseActiveSkill + (group + 1) * 100_000);

    public static SingleUseCooldown? CooldownFor(Player player, int effect, int level, int quality)
    {
        var skills = SkillsFor(player);
        var sources = GemSkillEffects(player).Where(g => g.Effect == effect).ToArray();
        if (sources.Length == 0)
        {
            if (skills.CooldownMs(effect, level) <= 0 || !IsDashMovementEffect(skills.EffectId(effect))) return null;
            var fallback = SingleUseCooldown.ForSkill(skills, Stats, effect, level,
                CharacterPlayerStats(player), skills.EffectStats(effect, level, quality).ToDictionary(s => s.Item1, s => s.Item2));
            return fallback is { } dash
                ? WithAreaCooldown(player, dash with { SharedGroup = 9 }, CharacterPlayerStats(player)) : null;
        }
        ushort source = player.CooldownSources.GetValueOrDefault(effect);
        return CooldownForSkill(player, sources.FirstOrDefault(g => g.Id == source).Name is not null ? source : sources[0].Id);
    }

    public static SingleUseCooldown? CooldownForSkill(Player player, ushort skillId)
    {
        var supported = SupportedSkill(player, skillId);
        // From the skill and the stats (Embrace Madness's also from its live state): kept with the skills (ActiveSkills).
        if (BuildScopeOf(player) is not { Building: true } && CurrentActiveSkills(player) is { } current
            && SkillsFor(player).EffectId(supported.Effect) != MadnessEffect)
        {
            return current.SkillGraphOf(player, skillId, supported).Cooldown;
        }
        return CooldownPlan(player, supported, CharacterPlayerStats(player));
    }

    /// <summary>The client-facing stored-use state of one skill, null when it has none.</summary>
    public static SingleUseCooldownState? SingleUseState(Player player, int effect, ushort skillId) =>
        player.SingleUseCooldowns.GetValueOrDefault(CooldownKey(player, effect, skillId));

    static void DeferPaidChannelCooldown(Player player, SupportedGem gem, CooldownUseTicket? ticket)
    {
        if (ticket is not { CooldownReset: false, State: { } state }
            || (SkillsFor(player).EffectId(gem.Effect) != BloodSacramentEffect
                && gem.Stats.GetValueOrDefault(Stat.ProjectileSpellCooldownModifierMs) <= 0)
            || player.PaidChannel is not { } payment
            || !state.DeferUseRecovery(ticket.UseVersion, payment.StartedAt)) return;
        int key = CooldownKey(player, payment.Effect, payment.Skill);
        player.PaidChannel = payment with { DeferredCooldown = (key, ticket.UseVersion, state) };
        SkillDynamic.MarkChanged(player, SkillDynamicKey.PaidChannel);
        if (player.ProjectileRuntime is { Active: true } session)
            session.Enqueue(() => SendNativeCooldownRefresh(player));
    }

    internal static void StartPaidChannelRecovery(Player player, ChannelPaymentReceipt? payment, double at)
    {
        if (payment?.DeferredCooldown is not { } deferred
            || !deferred.State.StartDeferredUseRecovery(deferred.Version, at)) return;
        if (player.SingleUseCooldowns.GetValueOrDefault(deferred.Key) != deferred.State) return;
        player.SkillReadyAt[deferred.Key] = at + deferred.State.RemainingSeconds;
        if (player.ProjectileRuntime is { Active: true } session)
            session.Enqueue(() => SendNativeCooldownRefresh(player));
    }

    // Ikiaho's Leadership: travel skills recover cooldowns faster (the level 1 spirit's 100 is a 2x rate).
    public static int TravelSkillCooldownSpeed(SkillCatalog skills, int effect,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own) =>
        skills.IsTravel(effect)
            ? GolemStat(player, Stat.TravelSkillCooldownSpeedPlusPct) + GolemStat(own, Stat.TravelSkillCooldownSpeedPlusPct)
            : 0;

    internal static long WardCooldownRecoveryPct(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own)
    {
        long per100 = (long)playerStats.GetValueOrDefault(Stat.CooldownRecoveryRatePlusPctPer100Ward)
            + own.GetValueOrDefault(Stat.CooldownRecoveryRatePlusPctPer100Ward);
        if (per100 == 0) return 0;
        uint ward = player.Pools.Ward;
        return ward < 100 ? 0 : per100 * (ward / 100u);
    }

    static SingleUseCooldown? CooldownPlan(Player player, SupportedGem supported, IReadOnlyDictionary<uint, int> playerStats)
    {
        var skills = SkillsFor(player);
        int effect = supported.Effect;
        if (effect < 0) return null;
        bool focus = skills.EffectId(effect) == FocusEffect;
        var own = supported.Stats;
        if (skills.EffectId(effect) is "Convocation" or "ConvocationOld" && Stat.BaseCooldownSpeedPlusPct is var recovery)
            own = new Dictionary<uint, int>(own) { [recovery] = own.GetValueOrDefault(recovery) + GolemStat(playerStats, Stat.ConvocationCooldownSpeedPlusPct) };
        if (skills.EffectId(effect) == "BrandRecall" && Stat.BaseCooldownSpeedPlusPct is var recallRecovery)
            own = new Dictionary<uint, int>(own) { [recallRecovery] = own.GetValueOrDefault(recallRecovery) + BrandRecallCooldownBonusPct(player, playerStats) };
        // Fold both flat Travel recovery and its per-Frenzy coefficient into this skill's own input.
        // The published standard count includes minimum charges and excludes converted Affliction Charges.
        if (skills.IsTravel(effect) && Stat.BaseCooldownSpeedPlusPct is var travelRecovery)
        {
            long coefficient = (long)GolemStat(playerStats, Stat.TravelSkillsCooldownSpeedPlusPctPerFrenzyCharge)
                + GolemStat(own, Stat.TravelSkillsCooldownSpeedPlusPctPerFrenzyCharge);
            long flat = TravelSkillCooldownSpeed(skills, effect, playerStats, own);
            if (coefficient != 0 || flat != 0)
                own = new Dictionary<uint, int>(own) { [travelRecovery] = ActorScale.Saturate((long)own.GetValueOrDefault(travelRecovery)
                    + flat + coefficient * Math.Max(0, GolemStat(playerStats, Stat.CurrentFrenzyCharges))) };
        }
        long Bonus(uint key) => (long)playerStats.GetValueOrDefault(key) + own.GetValueOrDefault(key);
        bool retaliation = skills.IsRetaliation(effect);
        long scoped = 0;
        bool frozenLegion = IsFrozenLegionEffect(skills.EffectId(effect));
        if (frozenLegion) scoped += Bonus(Stat.FrozenLegionCooldownSpeedPlusPct);
        long trapRecovery = Bonus(Stat.PlacingTrapsCooldownRecoveryPlusPct);
        int perMine = ActorScale.Saturate(Bonus(Stat.TrapCooldownSpeedPlusPctPerRecentMineDetonation));
        long trapUses = Bonus(Stat.TrapSkillAddedCooldownCount);
        if ((trapRecovery != 0 || perMine != 0 || trapUses != 0) && PlacedKind(supported).Trap)
        {
            scoped += trapRecovery;
            if (perMine != 0)
                scoped += (long)perMine * Math.Max(0, playerStats.GetValueOrDefault(Stat.NumberOfMinesDetonatedRecently));
        }
        else trapUses = 0;
        if (skills.EffectId(effect) is "BlinkArrow" or "BlinkArrowAltX" or "BlinkArrowAltY" or "BlinkArrowRoyale"
                or "MirrorArrow" or "MirrorArrowAltX" or "MirrorArrowAltY")
            scoped += Bonus(Stat.BlinkAndMirrorArrowCooldownSpeedPlusPct);
        if (IsFrostWall(skills.EffectId(effect)))
            scoped += Bonus(Stat.FrostWallCooldownSpeedPlusPct);
        if (skills.EffectId(effect) == AmbushEffect)
            scoped += Bonus(Stat.AmbushCooldownSpeedPlusPct);
        if (skills.EffectId(effect) == "TemporalRift")
            scoped += Bonus(Stat.TemporalRiftCooldownSpeedPlusPct);
        if (focus) scoped += Bonus(Stat.FocusCooldownSpeedPlusPct);
        // The map's movement-skill recovery (Pillars of Arun: "Players' Movement Skills have 200% increased Cooldown Recovery
        // Rate"); the player's own movement_skills_cooldown_speed_+% is SingleUseCooldown's.
        if (skills.IsMovement(effect))
            scoped += MapModsOf(player)?.Get(Stat.MapPlayersMovementSkillsCooldownSpeedPlusPct) ?? 0;
        if (Bonus(Stat.PactCooldownSpeedPlusPct) is long pact and not 0 && skills.HasType(effect, "Pact"))
            scoped += pact;
        scoped += WardCooldownRecoveryPct(player, playerStats, own);
        scoped += SpellslingerCooldownSpeedBonus(supported, playerStats);
        uint scopedRecovery = skills.IsGuard(effect) ? Stat.GuardSkillCooldownRecoveryPlusPct
            : retaliation ? Stat.CounterattacksCooldownRecoveryPlusPct : 0;
        if (scopedRecovery != 0 || scoped != 0)
        {
            if (scopedRecovery != 0) scoped += Bonus(scopedRecovery);
            if (scoped != 0)
                own = new Dictionary<uint, int>(own) { [Stat.BaseCooldownSpeedPlusPct] =
                    ActorScale.Saturate(scoped + own.GetValueOrDefault(Stat.BaseCooldownSpeedPlusPct)) };
        }
        int addedMilliseconds = skills.EffectId(effect) is "SummonSkeletons" or "SummonSkeletonsAltX" or
            "SummonSkeletonsAltY"
            ? ActorScale.Saturate((long)playerStats.GetValueOrDefault(Stat.SummonSkeletonsCooldownModifierMs)
                + own.GetValueOrDefault(Stat.SummonSkeletonsCooldownModifierMs))
            : focus ? ActorScale.Saturate(Bonus(Stat.FocusCooldownModifierMs))
            : own.GetValueOrDefault(Stat.ProjectileSpellCooldownModifierMs);
        addedMilliseconds = ActorScale.Saturate((long)addedMilliseconds + own.GetValueOrDefault(Stat.BaseCooldownModifierMs));
        long dischargeCooldown = IsDischarge(skills.EffectId(effect))
            ? (long)playerStats.GetValueOrDefault(Stat.DischargeCooldownOverrideMs)
                + own.GetValueOrDefault(Stat.DischargeCooldownOverrideMs) : 0;
        if (dischargeCooldown > 0 && skills.CooldownMs(effect, supported.Level) <= 0)
            addedMilliseconds = ActorScale.Saturate(dischargeCooldown);
        if ((GloveCurseTrigger(supported) ?? FindSpellslingerSupport(supported) ?? FocusTriggerSupport(supported)) is { } trigger)
        {
            int triggerCooldown = skills.CooldownMs(trigger.Gem.Effect, trigger.Gem.Level);
            int nativeCooldown = skills.CooldownMs(effect, supported.Level);
            addedMilliseconds = Math.Max(addedMilliseconds, triggerCooldown - nativeCooldown);
        }
        int minimumUses = 0;
        if ((BowKillSupport(supported) ?? KitavaCostSupport(supported) ?? SocketedKillSupport(supported)
                ?? PoetsPenSupport(supported) ?? AsenathSupport(supported) ?? MaloneySupport(supported)) is { } wornTrigger)
        {
            int triggerCooldown = skills.CooldownMs(wornTrigger.Gem.Effect, wornTrigger.Gem.Level);
            addedMilliseconds = Math.Max(addedMilliseconds, triggerCooldown - skills.CooldownMs(effect, supported.Level));
            minimumUses = skills.CooldownUses(wornTrigger.Gem.Effect, wornTrigger.Gem.Level);
        }
        addedMilliseconds = ActorScale.Saturate((long)addedMilliseconds
            + SkillCooldownMinusPctDeltaMs(skills.CooldownMs(effect, supported.Level) + addedMilliseconds, playerStats, own));
        if (SingleUseCooldown.ForSkill(skills, Stats, effect, supported.Level, playerStats, own, addedMilliseconds,
                minimumUses, managesActivePause: focus || skills.EffectId(effect) == PetrificationStatueEffect) is not { } plan)
            return null;
        if (skills.IsTravel(effect) && Bonus(Stat.TravelSkillCooldownSpeedPlusPctFinalFromFireRune) is < 0 and var travelPenalty)
        {
            double factor = Math.Max(0.01, 1 + travelPenalty / 100.0);
            plan = plan with { BaseMilliseconds = ActorScale.Saturate((long)Math.Ceiling(plan.BaseMilliseconds / factor)) };
        }
        if (dischargeCooldown > 0)
            plan = plan with { BaseMilliseconds = ActorScale.Saturate(dischargeCooldown) };
        if (skills.EffectId(effect) == MadnessEffect
            && SkillDynamic.RecordBool(SkillDynamicKey.MadnessActive, MadnessActiveLocked(player)))
            plan = plan with { BaseMilliseconds = plan.BaseMilliseconds
                + MadnessSkillValue(player, Stat.EmbraceMadnessAmountOfCooldownToGainMs) };
        long extraUses = trapUses + (frozenLegion ? Bonus(Stat.FrozenLegionAddedCooldownCount) : 0);
        // The ordinary support gets the right-ring modifier. The shared plan already counts Shockwave's global stat.
        if (skills.EffectId(effect) == ShockwaveEffect)
            extraUses += playerStats.GetValueOrDefault(Stat.LocalRightRingSlotShockwaveSupportAddedCooldownCount);
        if (extraUses != 0)
            plan = plan with { Uses = (int)Math.Clamp(plan.Uses + extraUses, 1, 255) };
        int? shared = skills.CooldownGroup(effect, supported.Level) switch
        {
            9 => 9,   // Blink
            GuardCooldownGroup when !skills.IsVaal(effect) => GuardCooldownGroup,
            1 when skills.IsWarcry(effect) && GolemStat(playerStats, Stat.WarcrySkillsShareCooldowns) != 0 => 1,
            // The skill bar's built-in Detonate Mines (D) and the Detonate Mines gem share one cooldown (poewiki Mine).
            MineDetonationCooldownGroup when IsMineDetonation(skills.EffectId(effect)) => MineDetonationCooldownGroup,
            _ => null
        };
        long more = retaliation ? Bonus(Stat.SupportExpertRetaliationCooldownSpeedPlusPctFinal) : 0;
        if (frozenLegion || IsGeneralsCryEffect(skills.EffectId(effect)))
            more += Bonus(Stat.FrozenLegionAndGeneralsCryActiveSkillCooldownSpeedPlusPctFinalFromSkillSpecificStat);
        return WithAreaCooldown(player, plan with { SharedGroup = shared }, playerStats, Math.Max(0, 1 + more / 100.0));
    }

    // A regular guard's cooldown is owned by the group, with the last used guard's base and recovery rate.
    // Cross-type shared cooldown groups (Ice Nova, Rain of Arrows, Toxic Rain, etc.) share one negative key,
    // and base / transfigured / Trarthan variants sharing a cooldown group share one canonical ActiveSkill key.
    public static int CooldownKey(Player player, int effect, int level)
    {
        var skills = SkillsFor(player);
        int group = skills.CooldownGroup(effect, level);
        if (group == GuardCooldownGroup && !skills.IsVaal(effect)) return GuardCooldownKey;
        if (IsCrossTypeSharedCooldownGroup(group) && !skills.IsVaal(effect)) return -1 - group;
        string? id = skills.EffectId(effect);
        if (group >= 0 && (IsDashMovementEffect(id) || IsSummonBeastialCompanionEffect(id)
            || id is TwisterEffect or CatStealthCryEffect))
            return -1 - group;
        if (group != BlinkCooldownGroup && !skills.IsVaal(effect)
            && BaseActiveSkillOfEffect(effect) is int baseActiveSkill and >= 0)
            return CanonicalActiveSkillKey(baseActiveSkill, group);
        return effect;
    }

    public static int CooldownKey(Player player, int effect, ushort skillId)
    {
        var gem = SupportedSkill(player, skillId);
        return gem.Effect == effect ? CooldownKey(player, effect, gem.Level) : CooldownKey(player, effect, 1);
    }

    /// <summary>Canonical key for trigger cooldown tracking across base, transfigured, Trarthan, and cross-type
    /// variants (Ice Nova, Rain of Arrows, Toxic Rain, etc.) when sharing cooldown type.</summary>
    public static int CanonicalTriggerCooldownKey(Player player, int effect, int level = 1)
    {
        var skills = SkillsFor(player);
        int group = skills.CooldownGroup(effect, level);
        if (group == GuardCooldownGroup && !skills.IsVaal(effect)) return GuardCooldownKey;
        if (IsCrossTypeSharedCooldownGroup(group) && !skills.IsVaal(effect)) return -1 - group;
        if (!skills.IsVaal(effect) && BaseActiveSkillOfEffect(effect) is int baseActiveSkill and >= 0)
            return CanonicalActiveSkillKey(baseActiveSkill, group);
        return effect;
    }

    internal static bool TriggerCooldownReadyLocked(Player player, int effect, int level, double now,
        bool sharedLinkedReady = true)
    {
        int triggerKey = CanonicalTriggerCooldownKey(player, effect, level);
        if (sharedLinkedReady && now < LinkedTriggersOf(player).ReadyAt.DirectGetValueOrDefault(triggerKey) - 1e-9) return false;
        int cdKey = CooldownKey(player, effect, level);
        if (player.SingleUseCooldowns.TryGetValue(cdKey, out var state))
        {
            state.Refresh(now, state.Rate);
            if (!state.Ready) return false;
        }
        else if (cdKey != triggerKey && player.SingleUseCooldowns.TryGetValue(triggerKey, out var sharedState))
        {
            sharedState.Refresh(now, sharedState.Rate);
            if (!sharedState.Ready) return false;
        }
        return true;
    }

    static (ushort Skill, int Key, SingleUseCooldown Plan, SingleUseCooldownState State)[] SharedCooldownPeers(
        Player player, int effect, int key, SingleUseCooldown cooldown, double now) =>
        cooldown.SharedGroup is null || key == GuardCooldownKey ? []
        : GemSkillEffects(player).Where(g => g.Effect != effect)
            .GroupBy(g => CooldownKey(player, g.Effect, g.Id)).Where(g => g.Key != key)
            .Select(g => (g.Key, Gem: g.FirstOrDefault(s => player.CooldownSources.GetValueOrDefault(s.Effect) == s.Id)
                is { Name: not null } previous ? previous : g.First()))
            .Select(p => (p.Key, p.Gem.Id, Plan: CooldownForSkill(player, p.Gem.Id)))
            .Where(p => p.Plan is { } peer && peer.SharedGroup == cooldown.SharedGroup)
            .Select(p => (p.Id, p.Key, p.Plan!.Value, CooldownStateLocked(player, p.Key, p.Plan.Value, now))).ToArray();

    static List<(SingleUseCooldownState State, int Version, ushort Skill)> SpendSharedCooldownPeers(Player player,
        int key, int effect, ushort? skill, SingleUseCooldown plan, double now,
        (ushort Skill, int Key, SingleUseCooldown Plan, SingleUseCooldownState State)[] peers)
    {
        if (skill is ushort source)
        {
            player.CooldownSources[effect] = source;
            player.CooldownSources[key] = source;
        }
        if (plan.SharedGroup is int shared) player.CooldownGroups[key] = shared;
        else player.CooldownGroups.Remove(key);
        // Blink peers recover their shared cooldown at the used Blink skill's recovery rate (including conditional bonuses).
        SingleUseCooldownState? blinkRateSource = plan.SharedGroup == BlinkCooldownGroup
            ? player.SingleUseCooldowns.GetValueOrDefault(key) : null;
        List<(SingleUseCooldownState, int, ushort)> receipts = [];
        foreach (var peer in peers)
        {
            if (!peer.State.TryUse(now, peer.Plan, sharedRateSource: blinkRateSource)) continue;
            player.CooldownGroups[peer.Key] = plan.SharedGroup!.Value;
            player.SkillReadyAt[peer.Key] = now + peer.State.RemainingSeconds;
            receipts.Add((peer.State, peer.State.UseVersion, peer.Skill));
        }
        return receipts;
    }

    public static SingleUseCooldownState CooldownStateLocked(Player player, int key, SingleUseCooldown plan, double now)
    {
        if (!player.SingleUseCooldowns.TryGetValue(key, out var state))
        {
            double legacyRemaining = Math.Max(0, player.SkillReadyAt.GetValueOrDefault(key) - now);
            state = new(now, plan.RecoveryRate, double.IsFinite(legacyRemaining)
                ? legacyRemaining * 1000 * (plan.RecoveryRate > 0 ? plan.RecoveryRate : 1) : plan.BaseMilliseconds,
                plan.BaseMilliseconds);
            if (legacyRemaining == 0 && plan.SharedGroup is int group)
            {
                var debt = player.SingleUseCooldowns.Where(e => player.CooldownGroups.TryGetValue(e.Key, out int peerGroup) && peerGroup == group)
                    .Select(e => e.Value).Select(s => { s.Refresh(now, s.Rate); return s; })
                    .Where(s => !s.FullyRecovered).OrderByDescending(s => s.SpentUses).FirstOrDefault();
                if (debt is not null)
                {
                    state.InheritDebt(debt, now, plan, useSourceRate: group == BlinkCooldownGroup);
                    player.CooldownGroups[key] = group;
                }
            }
            player.SingleUseCooldowns[key] = state;
        }
        if (key == GuardCooldownKey && !state.FullyRecovered) state.Refresh(now, state.Rate);
        else state.RefreshForPlan(now, plan.RecoveryRate);
        state.Capacity(plan.Uses);
        return state;
    }

    // Readiness, reservation and action side effects are one short critical section, before any echo/await.
    // An approach checks readiness without spending; arrival must reserve under its original action token.
    public static bool TryBeginCooldownUse(Player player, int effect, SingleUseCooldown? plan, bool instant,
        Action sideEffects, out CooldownUseTicket? ticket, int? actionToken = null, bool reserve = true, double? requestedAt = null)
        => TryBeginCooldownUseCore(player, effect, plan, instant, sideEffects, out ticket,
            actionToken, reserve, requestedAt, null);

    // admit: a use-specific condition checked in the same critical section, before any cost, cooldown use or charge is
    // spent (Flicker Strike needs a monster in range).
    public static bool TryBeginSkillCooldownUse(Player player, ushort skillId, int effect,
        SingleUseCooldown? plan, bool instant, Action sideEffects, out CooldownUseTicket? ticket,
        int? actionToken = null, bool reserve = true, double? requestedAt = null, Func<bool>? admit = null) =>
        TryBeginCooldownUseCore(player, effect, plan, instant, sideEffects, out ticket,
            actionToken, reserve, requestedAt, skillId, admit);

    /// <summary>Accepts an attack before its movement and action echo, with one time for readiness and the swing.</summary>
    public static bool TryBeginAttackUse(Player player, ushort skillId, int effect, double requestedAt,
        Action<double> sideEffects, out CooldownUseTicket? ticket, Func<double, bool>? admit = null) =>
        TryBeginAttackUse(player, skillId, effect, requestedAt, sideEffects, out ticket, admit, null, out _);

    readonly record struct AttackUseStart(int Action, int Epoch, int Interruption, int Teleports, double At);

    static bool TryBeginAttackUse(Player player, ushort skillId, int effect, double requestedAt,
        Action<double> sideEffects, out CooldownUseTicket? ticket, Func<double, bool>? admit,
        ushort? sequence, out AttackUseStart before)
    {
        using (ProjectileMutation(player))
        {
            double at = Math.Max(requestedAt, ProjectileWorldTime(player));
            before = new(player.ActionCount, player.ProjectileEpoch, player.ActionInterruptionGeneration,
                player.Walk.TeleportCount, at);
            return TryBeginCooldownUseCore(player, effect, CooldownForSkill(player, skillId), false,
                () => sideEffects(at), out ticket, null, true, at, skillId,
                admit is null ? null : () => admit(at), reserveAttack: true, triggered: false,
                advanceProjectiles: false, attackSequence: sequence);
        }
    }

    public static bool TryBeginCooldownUseCore(Player player, int effect, SingleUseCooldown? plan, bool instant,
        Action sideEffects, out CooldownUseTicket? ticket, int? actionToken, bool reserve, double? requestedAt,
        ushort? skillId, Func<bool>? admit = null, bool reserveAttack = false, bool triggered = false) =>
        TryBeginCooldownUseCore(player, effect, plan, instant, sideEffects, out ticket, actionToken, reserve,
            requestedAt, skillId, admit, reserveAttack, triggered, advanceProjectiles: true);

    static bool TryBeginCooldownUseCore(Player player, int effect, SingleUseCooldown? plan, bool instant,
        Action sideEffects, out CooldownUseTicket? ticket, int? actionToken, bool reserve, double? requestedAt,
        ushort? skillId, Func<bool>? admit, bool reserveAttack, bool triggered, bool advanceProjectiles,
        double? cooldownAt = null, ushort? attackSequence = null, double? attackDuration = null)
    {
        using (ProjectileMutation(player, advance: advanceProjectiles && !reserveAttack))
        {
            using var sourceAdmission = AscendancyPolicies.Enter(player, player.Character.MainAscendancy.Selection);
            ticket = null;
            string? effectId = SkillsFor(player).EffectId(effect);
            if (effectId is TwisterEffect or CatStealthCryEffect) return false;
            if (plan?.SharedGroup == BlinkCooldownGroup && effectId != WitheringStepEffect
                && WitheringStepActiveLocked(player, AreaTime(player))) return false;
            if (effectId == EnergyBladeEffect && (triggered || !CanUseEnergyBlade(player))) return false;
            if (effectId == BladefallVolleys.EffectId && skillId is ushort bladefall
                && !CanStartBladefall(player, bladefall)) return false;
            SingleUseCooldownState? state = null;
            StanceAdmissionPlan? stancePlan = null;
            int key = skillId is ushort requestedKey ? CooldownKey(player, effect, requestedKey)
                : plan?.SharedGroup == GuardCooldownGroup ? GuardCooldownKey : CooldownKey(player, effect, 1);
            var sharedUses = new List<(SingleUseCooldownState State, int Version, ushort Skill)>();
            if (player.Closed || player.LeavingArea || player.RageRetired || player.PlayerLife == 0 || player.Paused
                || requestedAt is double asked && PlayerActionBlocked(player, asked, AreaTime(player), instant)
                || actionToken is int original && player.ActionCount != original) return false;
            // Covers object/self and instant routes before creating or spending cooldown state or a new action.
            if (!triggered && skillId is ushort proxySkill && SkillProxyCapabilityRefusal(player, effect, proxySkill) is not null)
                return false;
            if ((skillId is ushort id ? ActorSkillInstanceDisabled(player, effect, id)
                    ?? TravelSkillsExceptDashDisabled(player, effect, id)
                : ActorSkillDisabled(player, effect)) is not null) return false;
            if (skillId is ushort requestedSkill && StanceCatalog.IsSource(SkillsFor(player).EffectId(effect)))
            {
                if (CurrentStanceSourceLocked(player, requestedSkill, effect) is not { } stanceSource) return false;
                plan = CooldownPlan(player, stanceSource.Supported, CharacterPlayerStats(player));
                double acceptedAt = AreaTime(player);
                if (reserve && !TryPlanStanceLocked(player, requestedSkill, effect, acceptedAt, out stancePlan)) return false;
            }
            if (!triggered && skillId is ushort manual && TriggerOnlyReason(player, SupportedSkill(player, manual)) is not null) return false;
            // A guard skill shares one cooldown with the other guard skills, and its own buff has to be over before a
            // new one starts: Immortal Call's cooldown does not recover during its effect, so it is ready again only
            // after the buff and its 3 s cooldown (real game and Path of Building). Refuse here, before a cooldown use,
            // a bypass charge or a cost is spent.
            if (skillId is not null && SkillsFor(player).IsGuard(effect)
                && !GuardReadyFor(player, SkillsFor(player).EffectId(effect), AreaTime(player))) return false;
            if (skillId is ushort selfBuffSkill && SelfBuffRefused(player, effect, selfBuffSkill, triggered) is not null)
                return false;
            if (AilmentBearerRefused(player, effect) is not null)
                return false;
            VaalUseReservation? vaal = null;
            double? vaalAttackDeadline = null;
            bool vaalPlacedProxy = false, vaalPlacedMine = false, vaalTotemProxy = false;
            if (skillId is ushort requested && GemSkillEffects(player)
                .Any(g => g.Id == requested && SkillsFor(player).VaalBudget(g.Effect, g.Level) is not null))
            {
                // No action/movement, cooldown reservation or payment for an unsupported/underfunded Vaal use.
                if (!CurrentGameRules || !VaalExecutor(player, effect) || (vaal = PlanVaalUse(player, requested)) is null || !CanPayVaalUse(player, vaal))
                    return false;
                if (reserve && !TryVaalAttackDeadline(player, vaal, out vaalAttackDeadline)) return false;
                if (reserve)
                {
                    var kind = PlacedKind(SupportedSkill(player, requested));
                    // Intrinsic Vaal traps/mines are placed too: each placed copy spends one stored Vaal use.
                    vaalPlacedProxy = kind.Trap || kind.Mine;
                    vaalPlacedMine = kind.Mine;
                    vaalTotemProxy = !vaalPlacedProxy && IsTotemSkill(player, requested);
                    var world = player.RampageWorld;
                    if (!player.OwnedCombatWorker.Bind(player, CombatLifetime!, world.SourceOwner, world, out long generation))
                        return false;
                    if (KtashSpellFor(player, requested, vaal.Effect) is { } ktash)
                        vaal = vaal with { Ktash = ktash, PreventionSeconds = vaal.PreventionSeconds * ktash.PreventionMore };
                    vaal.WorkGeneration = generation;
                }
            }
            (ushort Skill, double At, double Seconds)? attack = null;
            if (reserveAttack)
            {
                if (!reserve || skillId is not ushort attacking || !SkillsFor(player).IsAttack(effect)
                    || IsTotemSkill(player, attacking) || vaal is not null) return false;
                double at = requestedAt ?? ProjectileWorldTime(player);
                double seconds = attackDuration ?? (attackSequence is ushort seq
                    ? SupportedAttackSeconds(player, attacking, seq) : SupportedAttackSeconds(player, attacking));
                if (!AttackReadyAt(player, at, MeleeRepeatAttackDeadline(player, at), seconds)) return false;
                attack = (attacking, at, seconds);
            }
            if (skillId is ushort banner && BannerAuraRow(SkillsFor(player).EffectId(effect)) != 0
                && !CanUseBanner(player, banner, triggered)) return false;
            var opportunity = RetaliationOpportunity(effectId);
            if (opportunity is { } retaliation && (triggered || skillId is not ushort retaliationSkill
                || !RetaliationReady(player, retaliationSkill, retaliation.Event, AreaTime(player))))
                return false;
            if (effectId == BloodSacramentEffect && (triggered || skillId is not ushort blood
                || !CanStartBloodSacrament(player, blood))) return false;
            if (admit is not null && !admit()) return false;
            int? totemPlacements = null;
            int frozenLegionUses = 0;
            ChargeType? bypass = null;
            bool cooldownReset = false, retainRetaliationUse = false;
            int resetBaseMilliseconds = 0;
            ushort? payer = reserve && vaal is null && skillId is ushort candidate && PaysOnUse(player, candidate, effect)
                ? candidate : null;
            if (payer is ushort paying && !CanPaySkillCost(player, paying)) return false;
            // Placed/totem Vaal proxy counts roll RNG only after every non-mutating admission gate above has passed.
            if (reserve && vaal is not null && vaalPlacedProxy)
            {
                // Each placed proxy (including intrinsic Vaal traps/mines) is created with one stored use's souls.
                vaal = PlanVaalPlacedProxy(player, vaal, vaalPlacedMine);
                if (vaal is null) return false;
            }
            else if (reserve && vaal is not null && vaalTotemProxy)
            {
                // Each totem proxy likewise needs its own stored use; place what the souls can pay for.
                vaal = PlanVaalTotemProxy(player, vaal.Skill, vaal);
                if (vaal is null) return false;
            }
            if (plan is { } cooldown)
            {
                double now = cooldownAt ?? AreaTime(player);
                state = CooldownStateLocked(player, key, cooldown, now);
                if (key == GuardCooldownKey && !state.Ready) return false;
                // Howlcrack: "Non-Instant Warcries ignore their Cooldown when Used"; a triggered or instant warcry keeps its cooldown.
                var supported = skillId is ushort requestedForLevel ? SupportedSkill(player, requestedForLevel) : (SupportedGem?)null;
                bool ignoresCooldown = IgnoresCooldown(player, effect, PlayerStatValues(player), supported?.Stats, triggered, instant);
                int triggerKey = CanonicalTriggerCooldownKey(player, effect, supported?.Level ?? 1);
                if (!ignoresCooldown && now < LinkedTriggersOf(player).ReadyAt.DirectGetValueOrDefault(triggerKey) - 1e-9)
                {
                    if (triggered || CooldownBypassCharge(player, effect, skillId) is not { } triggerBypass
                        || !ChargesOf(player).CanSpend(triggerBypass)) return false;
                    bypass = triggerBypass;
                }
                var peers = SharedCooldownPeers(player, effect, key, cooldown, now);
                state.RefreshForPlan(now, cooldown.RecoveryRate);
                state.Capacity(cooldown.Uses);
                if (reserve && IsFrozenLegionEffect(effectId))
                    frozenLegionUses = Math.Max(0, state.Uses - state.SpentUses);
                if (ignoresCooldown)
                {
                    if (reserve && SkillsFor(player).IsRetaliation(effect))
                        CooldownResetTriggered(player, effect, skillId, AreaRng(player), out retainRetaliationUse);
                    cooldownReset = reserve;
                    resetBaseMilliseconds = reserve ? cooldown.BaseMilliseconds : 0;
                }
                else if (bypass is null && reserve && state.Ready && (!triggered || !SkillsFor(player).IsGuard(effect))
                    && CooldownResetTriggered(player, effect, skillId, AreaRng(player), out retainRetaliationUse))
                {
                    cooldownReset = true;
                    resetBaseMilliseconds = cooldown.BaseMilliseconds;
                }
                else if (bypass is null && (reserve ? !state.TryUse(now, cooldown) : !state.Ready))
                {
                    // Cooling down: a skill with a cooldown bypass is used for a charge instead (CooldownBypass).
                    if (triggered || CooldownBypassCharge(player, effect, skillId) is not { } charge
                        || !ChargesOf(player).CanSpend(charge)) return false;
                    bypass = charge;
                }
                if (reserve && skillId is ushort totemSkill && IsTotemSkill(player, totemSkill))
                {
                    // Each totem uses a stored cooldown, but the placement skill pays once per action.
                    bool totemFree = !triggered && TotemIgnoresCooldown(supported?.Stats);
                    totemPlacements = bypass is null && (totemFree || !cooldownReset && state.Ready)
                        && TotemLimit(player, totemSkill) >= 2 && WantsTwoTotems(player, totemSkill)
                        && (totemFree || state.TryUse(now, cooldown)) ? 2 : 1;
                }
                player.SkillReadyAt[key] = now + state.RemainingSeconds;
                if (reserve && bypass is null && !cooldownReset)
                    sharedUses = SpendSharedCooldownPeers(player, key, effect, skillId, cooldown, now, peers);
            }
            // The accepted use pays its cost now, with its cooldown use or bypass charge, as the client pays at the start of
            // the use: a later failure (mana spent in between, a cast stopped before its effect) cannot leave the use spent
            // and unpaid, and an accepted use is never refunded. A bypass charge is committed with the quoted cost,
            // since losing the charge may itself change that cost.
            (double Main, double Off)? preBypassAttackSeconds = null;
            if (bypass == ChargeType.Frenzy && skillId is ushort bypassSkill && SkillsFor(player).IsAttack(effect))
            {
                double main = SupportedAttackSeconds(player, bypassSkill, AttackHand.Main);
                double off = OffhandWeaponFor(player) is not null
                    ? SupportedAttackSeconds(player, bypassSkill, AttackHand.Off)
                    : main;
                preBypassAttackSeconds = (main, off);
            }
            (uint Mana, uint Life)? paid = null;
            if (payer is ushort accepted && (plan is not null || attack is not null))
            {
                if (!PayMana(player, accepted, out uint mana, out uint life, 100, cooldownBypass: bypass, triggered: triggered)) return false;
                paid = (mana, life);
            }
            else if (reserve && bypass is { } unpaidBypass && !ChargesOf(player).Spend(unpaidBypass)) return false;
            // Defer charge buff/stat presentation until the action's 0x01ab reaches the wire (SendNativeCooldownRefresh
            // or cancellation releases it; the 0.15 s deadline is a safety cap). Otherwise 0x01c2/0x01c1 can arrive before
            // 0x01ab, causing the client's 0x141ea4290 to decrement the charge buff a second time or fail on the last charge.
            if (reserve && bypass is { } spentBypass)
                ChargesOf(player).HoldPresentation(spentBypass, AreaTime(player) + 0.15);
            bool retaliationCritical = false;
            if (reserve && opportunity is { } spent)
            {
                if (!retainRetaliationUse) SpendRetaliationWindow(player, spent);
                GainRandomRetaliationRequirement(player, effect, AreaTime(player));
                if (payer is null || paid is not null)
                {
                    player.RecentEvents.Record(StatConditions.UsedRetaliation, AreaTime(player));
                    retaliationCritical = RecordRetaliationUse(player, effect, AreaTime(player));
                }
            }
            // Snapshot the charges still held after paying any cooldown bypass. A later charge gain or expiry
            // must not change the attack already admitted by this ticket.
            int? enduranceCharges = null;
            if (reserve && plan is not null && skillId is ushort chargeAttack && SkillsFor(player).IsAttack(effect)
                && Stat.ActiveSkillAttackDamagePlusPctFinalPerEnduranceCharge is var perCharge
                && GolemStat(SupportedSkill(player, chargeAttack).Stats, perCharge) != 0)
                enduranceCharges = EffectiveEnduranceCharges(player);
            if (!instant) CancelMeleeRepeats(player, requestedAt ?? ProjectileWorldTime(player));
            if (attack is { } swing)
                player.NextAttackAt = AttackTiming.After(swing.At, player.NextAttackAt, swing.Seconds);
            sideEffects();
            if (!instant && reserve && !triggered && (plan is not null || attack is not null) && skillId is ushort nonInstantSkill)
                RecordNonInstantSkillBusyLocked(player, nonInstantSkill, effect, 0, player.ActionCount, AreaTime(player));
            if (reserve && vaal is not null && !CommitVaalUse(player, vaal, vaalAttackDeadline)) return false;
            StanceUseReceipt? stance = stancePlan is { } committedPlan && skillId is ushort receiptSkill
                ? ApplyStancePlanLocked(player, receiptSkill, committedPlan, player.ActionCount, player.ProjectileEpoch)
                : null;
            if (plan is not null || stance is not null || attack is not null) ticket = new(effect, player.ActionCount, player.ProjectileEpoch,
                instant, reserve, bypass is null ? state : null, bypass is null ? state?.UseVersion ?? 0 : 0, stance)
            {
                SharedUses = sharedUses, Paid = paid, Attack = attack, TotemPlacements = totemPlacements,
                PreBypassAttackSeconds = preBypassAttackSeconds,
                FrozenLegionUses = frozenLegionUses,
                RetaliationCritical = retaliationCritical,
                CooldownReset = cooldownReset, ResetBaseMilliseconds = resetBaseMilliseconds
            };
            if (ticket is not null) ticket.EnduranceChargesAfterCost = enduranceCharges;
            return true;
        }
    }

    /// <summary>totem_ignores_cooldown on the totem skill itself (Decoy Totem): casting it ignores its cooldown.
    /// </summary>
    public static bool TotemIgnoresCooldown(IReadOnlyDictionary<uint, int>? own) =>
        own is not null && own.GetValueOrDefault(Stat.IsTotem) != 0
            && own.GetValueOrDefault(Stat.TotemIgnoresCooldown) != 0;

    /// <summary>totem_ignores_vaal_skill_cost on the totem skill itself (Vaal Ancestral Warchief): its Vaal use
    /// pays no souls.</summary>
    public static bool TotemIgnoresVaalSoulCost(IReadOnlyDictionary<uint, int> own) =>
        own.GetValueOrDefault(Stat.IsTotem) != 0 && own.GetValueOrDefault(Stat.TotemIgnoresVaalSkillCost) != 0;

    // Mirrors Client/Game.exe 0x142826ae0 (virtual_skill_ignores_cooldown, 0x29d0) and 0x14288f17e
    // (skill_is_instant, 0x2064): Howlcrack ("Non-Instant Warcries ignore their Cooldown when Used").
    static bool IgnoresCooldown(Player player, int effect, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? own, bool triggered, bool instant = false)
    {
        if (playerStats.GetValueOrDefault(Stat.SkillIgnoresCooldown) != 0
            || own is not null && own.GetValueOrDefault(Stat.SkillIgnoresCooldown) != 0
            || !triggered && TotemIgnoresCooldown(own))
            return true;
        var skills = SkillsFor(player);
        if (triggered || instant || !skills.IsWarcry(effect)
            || own is not null && own.GetValueOrDefault(Stat.SkillIsTriggered) != 0)
            return false;
        if (playerStats.GetValueOrDefault(Stat.NonInstantWarcriesHaveNoCooldown) == 0
            && (own is null || own.GetValueOrDefault(Stat.NonInstantWarcriesHaveNoCooldown) == 0))
            return false;
        bool isInstant = skills.IsInstant(effect)
            || playerStats.GetValueOrDefault(Stat.WarcriesAreInstant) != 0
            || own is not null && (own.GetValueOrDefault(Stat.WarcriesAreInstant) != 0
                || own.GetValueOrDefault(Stat.BaseSkillIsInstant) != 0
                || own.GetValueOrDefault(Stat.SkillIsInstant) != 0);
        return !isInstant;
    }

    // Native instant cooldown reset / prevention stats (Client/Game.exe 0x141ef06bd..0x141ef0765, 0x141ef0b83):
    // 0x50cd (retaliation_skill_keep_use_requirement_and_prevent_cooldown_on_use_chance_%) for Retaliation skills,
    // and 0x52e2 (base_cooldown_refresh_chance_%) for any skill with a cooldown.
    internal const uint RetaliationPreventCooldownStat = Stat.RetaliationSkillKeepUseRequirementAndPreventCooldownOnUseChancePct;
    internal const uint BaseCooldownRefreshChanceStat = Stat.BaseCooldownRefreshChancePct;

    static int EffectiveEnduranceCharges(Player player) => StandardChargeCount(player, ChargeType.Endurance);

    internal static bool CooldownResetTriggered(Player player, int effect, ushort? skillId, Random random) =>
        CooldownResetTriggered(player, effect, skillId, random, out _);

    static bool CooldownResetTriggered(Player player, int effect, ushort? skillId, Random random, out bool retainRetaliationUse)
    {
        retainRetaliationUse = false;
        // These non-Guard buffs own their cooldown separately from the stored-use ticket.
        if (SkillsFor(player).EffectId(effect) is WitheringStepEffect or BerserkEffect) return false;
        var stats = PlayerStatValues(player);
        var own = skillId is ushort id ? SupportedSkill(player, id).Stats : null;
        int Value(uint key) => (int)Math.Clamp((long)stats.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0),
            int.MinValue, int.MaxValue);
        retainRetaliationUse = SkillsFor(player).IsRetaliation(effect)
            && RandomRolls.Chance(Value(RetaliationPreventCooldownStat), 100, random);
        return retainRetaliationUse || RandomRolls.Chance(Value(BaseCooldownRefreshChanceStat), 100, random);
    }

    // A link gem links its target with no upfront cost, only its cost over time (CastLink).
    public static bool IsLinkSkill(Player player, int effect) => LinkSkills.Buffs.ContainsKey(SkillsFor(player).EffectId(effect) ?? "");

    // An aura or stance that is not a trap or mine toggles its reservation instead of paying a cost (ToggleAura).
    public static (int Flat, int Percent)? ToggledReservation(Player player, ushort skillId) =>
        PlacedKind(SupportedSkill(player, skillId)) is { Trap: false, Mine: false } ? SupportedReservation(player, skillId) : null;

    // Whether a use of the skill pays its cost when it starts (CastGemSkill's PayMana), not a link's or a toggle's.
    static bool PaysOnUse(Player player, ushort skillId, int effect) =>
        !IsLinkSkill(player, effect) && BannerAuraRow(SkillsFor(player).EffectId(effect)) == 0
        && CooldownTriggerController(SkillsFor(player).EffectId(effect)) == 0
        && ToggledReservation(player, skillId) is null;

    // The charge a skill spends to be used while it cools down (CooldownBypass), null when it has no bypass.
    static ChargeType? CooldownBypassCharge(Player player, int effect, ushort? skillId)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(g => skillId is ushort id ? g.Id == id : g.Effect == effect);
        if (gem.Name is null || gem.Effect != effect) return null;
        int type = SkillsFor(player).CooldownBypassType(effect, gem.Level);
        string? effectId = SkillsFor(player).EffectId(effect);
        bool power = GolemStat(SupportedSkill(player, gem.Id).Stats, CooldownBypass.PowerOverride) != 0
            || CooldownBypass.FlickerVigilantOverride(effectId, type)
                && GolemStat(CharacterPlayerStats(player), CooldownBypass.FlickerVigilantPowerOverride) != 0
            || effectId == "ColdSnap" && GolemStat(CharacterPlayerStats(player), Stat.ColdSnapUsesAndGainsPowerChargesInsteadOfFrenzy) != 0;
        return CooldownBypass.Charge(type, power);
    }

    public static void RefreshSingleUseCooldowns(Player player)
    {
        if (player.SingleUseCooldowns.Count == 0) return;
        var plans = GemSkillEffects(player).GroupBy(g => CooldownKey(player, g.Effect, g.Id)).ToDictionary(g => g.Key, g =>
        {
            ushort preferred = player.CooldownSources.GetValueOrDefault(g.Key);
            if (preferred != 0)
            {
                var matched = g.Where(skill => skill.Id == preferred)
                    .Select(skill => CooldownForSkill(player, skill.Id)).FirstOrDefault(plan => plan is not null);
                if (matched is not null) return matched;
            }
            var byEffect = g.Where(skill => player.CooldownSources.GetValueOrDefault(skill.Effect) == skill.Id)
                .Select(skill => CooldownForSkill(player, skill.Id)).FirstOrDefault(plan => plan is not null);
            if (byEffect is not null) return byEffect;
            return g.Key == GuardCooldownKey ? null
                : g.Select(skill => CooldownForSkill(player, skill.Id)).FirstOrDefault(plan => plan is not null);
        });
        double now = AreaTime(player);
        foreach (var (key, state) in player.SingleUseCooldowns.ToArray())
        {
            if (!plans.TryGetValue(key, out var plan)) continue; // Removal does not reset a spent use.
            if (plan is { } updated) state.RefreshForPlan(now, updated.RecoveryRate);
            else state.Refresh(now, state.Rate);
            if (plan is { } current) state.Capacity(current.Uses);
            player.SkillReadyAt[key] = now + state.RemainingSeconds;
            // Keep active/held shared state when unequipping a cooldown variant leaves a 0 ms base gem on the same key.
            if (plan is null && key != GuardCooldownKey && state.FullyRecovered && !state.RecoveryFrozen)
                player.SingleUseCooldowns.Remove(key);
        }
    }

    public static byte[]? NativeCooldownRefresh(Player player, int epoch,
        Func<IReadOnlyList<(ushort Id, int Effect)>> currentSkills)
    {
        if (!player.ProjectileActive(epoch) || player.PlayerLife == 0) return null;
        double now = AreaTime(player);
        var updates = new List<SingleUseCooldownUpdate>();
        var synchronized = new List<SingleUseCooldownState>();
        foreach (var (id, effect) in currentSkills())
        {
            int key = CooldownKey(player, effect, id);
            if (!player.ClientSkillIds.Contains(id) || !player.SingleUseCooldowns.TryGetValue(key, out var state)
                || key == -1 - 36 && state.NativeSkillId != id) continue;
            state.Refresh(now, state.Rate);
            if (!state.NativeRefreshDue(player.Connection.ServerFrame)) continue;
            updates.Add(new(id, state.RecoveryFrozen ? state.TotalBaseMilliseconds / 1000f
                    : state.FullyRecovered ? 0 : (float)(Math.Min(state.RemainingBaseMilliseconds, state.TotalBaseMilliseconds) / 1000),
                state.TotalBaseMilliseconds / 1000f, state.RecoveryFrozen ? 0f : (float)state.Rate, state.SpentUses));
            synchronized.Add(state);
        }
        if (updates.Count == 0) return null;
        bool detonation = CanDetonateMines(player);
        var bytes = InstanceEntities.PlayerSingleUseCooldowns(player.Id, updates, canDetonateMines: detonation);
        RecordDetonationPublished(player, detonation);
        foreach (var state in synchronized) state.NativeRefreshed();
        return bytes;
    }

    // A predictive client's cooldown-bypass action (0x141ea4290) decrements its local charge buff before the server
    // receives the request. When the server ignores or refuses that use without spending a charge, re-publish the
    // charge buff so the client does not drain to 0 and lock out chaining until the cooldown expires.
    internal static void ResyncPredictiveBypassCharge(Player player, ushort skillId, int effect)
    {
        if (player.Connection.LockstepClient) return;
        if (SingleUseState(player, effect, skillId) is not { Ready: false }) return;
        if (CooldownBypassCharge(player, effect, skillId) is not { } charge) return;
        var charges = ChargesOf(player);
        if (charges.CanSpend(charge)) charges.ResyncPresentation(charge);
    }

    static byte[]? DueCooldownRecord(Player player, int epoch) =>
        NativeCooldownRefresh(player, epoch, () => GemSkillEffects(player)
            .Where(g => CooldownFor(player, g.Effect, g.Level, g.Quality) is not null)
            .Select(g => (g.Id, g.Effect)).ToArray());

    public static Task SendNativeCooldownRefresh(Player player)
    {
        if (ChargeSessions.TryGetValue(player, out var charges)) charges.ReleasePresentation();
        if (player.SingleUseCooldowns.Count == 0) return Task.CompletedTask;
        bool dirty = false;
        foreach (var s in player.SingleUseCooldowns.Values)
            if (s.NativeRefreshDue(player.Connection.ServerFrame)) { dirty = true; break; }
        if (!dirty) return Task.CompletedTask;
        int epoch = player.ProjectileEpoch;
        Func<byte[]?> build = () => DueCooldownRecord(player, epoch);
        // Follow world-record order. An action executed at the lockstep delimiter may also defer its cooldown correction
        // to the next frame so the client can consume the use first.
        if (InAreaFrame(player))
        {
            if (build() is { Length: > 0 } bytes)
                Program.ToArea(player, bytes, "0x02bc player active cooldown progress/rate refresh", only: player);
            return Task.CompletedTask;
        }
        return SendOwnWorldRecord(player, [], "0x02bc player active cooldown progress/rate refresh", atGate: build);
    }
}

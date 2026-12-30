using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

// Serving a lockstep client (07 §6), as GGG's server does it. Everything that differs from GGG on purpose is in
// Lockstep.Differences.cs, not here.
public static partial class Game
{
    // Stationary aimed channels coalesce ground aim updates on a 50 ms gate; CycloneChannelled::Tick repaths every 100 ms.
    const double StationaryChannelAimInterval = .05;
    const double CycloneRepathInterval = .10;

    sealed class LockstepPreFrameWork
    {
        public readonly List<(double Due, Func<double, Task> Run, Action? Cancel)> Pending = [];
    }
    static readonly RuleTable<Player, LockstepPreFrameWork> LockstepPreFrames = new();
    static readonly object LockstepPreFramesGate = new();
    static bool LockstepPreFramesRetired;

    // Runs a continuation inside the lockstep pre-frame pass of the frame at/after `due`. Used by Multistrike Flicker
    // Strike repeats so their 0x01b7 lands on the repeat's exact frame before Move cut-ins are considered.
    internal static void ScheduleLockstepPreFrame(Player player, double due, Func<double, Task> run, Action? cancel = null)
    {
        bool rejected = false;
        lock (LockstepPreFramesGate)
        {
            if (LockstepPreFramesRetired)
                rejected = true;
            else
            {
                var work = LockstepPreFrames.GetValue(player, static _ => new());
                work.Pending.Add((due, run, cancel));
            }
        }
        if (rejected) cancel?.Invoke();
    }

    static async Task RunLockstepPreFrames(Player player, double frameStart)
    {
        while (true)
        {
            Func<double, Task>? run = null;
            lock (LockstepPreFramesGate)
            {
                if (LockstepPreFramesRetired || !LockstepPreFrames.TryGetValue(player, out var work)) return;
                int best = -1;
                for (int i = 0; i < work.Pending.Count; i++)
                    if (work.Pending[i].Due <= frameStart + 1e-6
                        && (best < 0 || work.Pending[i].Due < work.Pending[best].Due)) best = i;
                if (best >= 0)
                {
                    run = work.Pending[best].Run;
                    work.Pending.RemoveAt(best);
                }
            }
            if (run is null) return;
            await run(frameStart);
        }
    }

    internal static void ClearLockstepPreFrames(Player player)
    {
        player.Connection.Performance.CancelLockstepRequests();
        List<Action>? cancels = null;
        lock (LockstepPreFramesGate)
        {
            if (!LockstepPreFrames.TryGetValue(player, out var work)) return;
            for (int i = 0; i < work.Pending.Count; i++)
                if (work.Pending[i].Cancel is { } cancel) (cancels ??= []).Add(cancel);
            work.Pending.Clear();
            LockstepPreFrames.Remove(player);
        }
        if (cancels is not null)
            foreach (var cancel in cancels) cancel();
    }

    internal static void ClearAllLockstepPreFramesOnUnload()
    {
        List<Action>? cancels = null;
        lock (LockstepPreFramesGate)
        {
            LockstepPreFramesRetired = true;
            foreach (var (player, work) in LockstepPreFrames.ToArray())
            {
                for (int i = 0; i < work.Pending.Count; i++)
                    if (work.Pending[i].Cancel is { } cancel) (cancels ??= []).Add(cancel);
                work.Pending.Clear();
                LockstepPreFrames.Remove(player);
            }
        }
        if (cancels is not null)
            foreach (var cancel in cancels) cancel();
    }

    internal static void ResetLockstepPreFramesOnLoad()
    {
        lock (LockstepPreFramesGate) LockstepPreFramesRetired = false;
    }

    internal static double LockstepFrameStartOr(Player player, double fallback) =>
        player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame ? frame.Start : fallback;

    // Skills whose action start emits an immediate 0x01b7 Teleport (or a pre-queued travel slide) must not be
    // pre-queued in Actor+0x1c0: the queued 0x01ab records Actor+0x264=oldStand, then the teleport moves the client
    // and StartQueuedAction reverts it. They also wait out the client's 30 ms action throttle so CanStartAction
    // accepts the 0x01ab synchronously before 0x01b7.
    static bool LockstepSkillCannotPreQueue(Player player, ushort skill)
    {
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem = default;
        bool found = false;
        foreach (var row in GemSkillEffects(player))
            if (row.Id == skill) { gem = row; found = true; break; }
        if (!found || gem.Name is null) return false;
        var skills = SkillsFor(player);
        string? effect = skills.EffectId(gem.Effect);
        if (effect is null) return false;
        if (skills.ActionHash(gem.Effect) == FlickerStrike.Action) return true;
        if (effect is "FlickerStrike" or "VaalFlickerStrike" or "Ambush" or "Bodyswap" or "BodyswapAltX"
            or "BodyswapTriggered" or "ConsecratedPath" or "ConsecratedPathAltX"
            or "LightningWarp" or "LightningWarpHardMode" or "LightningWarpRoyale" or "VaalLightningWarpInstant"
            or "ChargedDash" or "ChargedDashAltX" or "FlameDash" or "FlameDashAltX" or "FlameDashAltY"
            or "FlameDashHardMode" or "FlameDashRoyale" or "ChainHook" or "SmokeMine"
            || effect.StartsWith("WhirlingBlades", StringComparison.Ordinal)
            || effect.StartsWith("Frostblink", StringComparison.Ordinal)
            || IsLeapSlam(player, gem.Effect)) return true;
        var supported = SupportedSkill(player, skill);
        return SocketedFlameDashTriggerEquipped(player, supported)
            || TriggeredTeleportPayloadForSource(player, supported, skill);
    }

    static bool IsTeleportTriggerPayloadKind(TriggerPayloadKind kind) =>
        kind is TriggerPayloadKind.Frostblink or TriggerPayloadKind.WintryBlast or TriggerPayloadKind.FlameDash
            or TriggerPayloadKind.Ambush or TriggerPayloadKind.LightningWarp or TriggerPayloadKind.Bodyswap
            or TriggerPayloadKind.BodyswapSacrifice;

    // A queued source skill may trigger a linked or item-granted teleport payload during its pre-tick window.
    // Those payloads emit 0x01b7, so they must share the same no-pre-queue and 30 ms throttle guard as direct teleports.
    static bool TriggeredTeleportPayloadForSource(Player player, SupportedGem source, ushort sourceSkill)
    {
        uint host = source.WornGrant?.Host ?? source.Host;
        foreach (var row in GemSkillEffects(player))
        {
            if (row.Id == sourceSkill || row.Name is null) continue;
            var payload = SupportedSkill(player, row.Id);
            if (payload.Host != host) continue;
            if (source.WornGrant is null && payload.WornGrant is null && payload.Group != source.Group) continue;
            TriggerPayloadResolution resolution;
            if (TriggerSourceFamilyOfGem(payload) is { } family)
                resolution = ResolveTriggerPayload(player, row.Id, payload, family);
            else
            {
                resolution = ResolveTriggerPayload(player, row.Id, payload, TriggerSourceFamily.Spell);
                if (!resolution.Available)
                    resolution = ResolveTriggerPayload(player, row.Id, payload, TriggerSourceFamily.ItemGrant);
            }
            if (resolution.Available && IsTeleportTriggerPayloadKind(resolution.Kind)) return true;
        }
        return false;
    }

    static bool HeldLockstepAimedChannel(Player player) =>
        player.Connection.LockstepClient && player.LockstepSkill.Held
            && player.LockstepSkill.Channel == player.ChannelSkillSequence
            && (player.ChannelMovement.Skill != 0 && player.ChannelMovement.Skill == player.ChannelSkill
                || CurrentChargedDash(player) is not null
                || CurrentDivineIre(player) is not null
                || CurrentStormbind(player) is not null
                || ActiveWitherChannel(player) is not null
                || ActiveAimedPulseChannel(player) is not null
                || IsBladeFlurryChannelling(player, player.ChannelSkill, player.ChannelGeneration, player.ActionCount));

    // C→S 0x18e, 0x18f, 0x192, 0x195 and 0x196, which a client sends only in lockstep. They only change what the player asks
    // for: everything starts in the frame pass, as on GGG's server, which answers a click at the next frame start and the
    // rest from the player's own tick. The offsets are from the client's cell, and GGG's target is that cell plus the
    // offset: where the cursor is (median 0.8 cells off over 5 300 requests, moving or not). The newest request wins. A request made during a
    // swing comes with u8 3, and is served like any other.
    public static void OnLockstepRequest(Player player, ushort id, byte[] bytes) => ApplyLockstepRequest(player, id, bytes);

    // Returns false when the request was ignored/rejected and will produce no action response, so telemetry does not
    // leave a stale pending wait. Synchronous callers observe a failed terminal close here.
    internal static bool ApplyLockstepRequest(Player player, ushort id, byte[] bytes)
    {
        bool accepted = ApplyLockstepRequestCore(player, id, bytes, out var terminal);
        if (terminal.IsCompletedSuccessfully) return accepted;
        _ = terminal.ContinueWith(t => Console.WriteLine(
            $"[gateway] {player.Connection.Remote} lockstep 0x{id:x4} terminal NPC close failed: "
            + $"{t.Exception?.GetBaseException().Message}"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return accepted;
    }

    // Production dispatch awaits the terminal NPC close before the handler reports completion.
    internal static bool ApplyLockstepRequest(Player player, ushort id, byte[] bytes, out Task terminal) =>
        ApplyLockstepRequestCore(player, id, bytes, out terminal);

    static bool ApplyLockstepRequestCore(Player player, ushort id, byte[] bytes, out Task terminal)
    {
        terminal = Task.CompletedTask;
        var here = LockstepClientCell(player, player.Connection.LockstepFrame?.Start ?? AreaTime(player));
        if (id == InstanceProtocol.LockstepMoveStartId)
        {
            var click = InstanceProtocol.ReadLockstepMoveStart(bytes);
            // An object interaction owns this press. A ground pickup releases it once the item is gone; a stationary
            // interactable (chest/stash/waypoint/transition) releases it once the walk-up/interaction finishes.
            bool move = SkillsFor(player).ActionName(click.SkillId) == "Move";
            if (move && (click.Flags & InstanceTransfer.InitialPressFlag) == 0 && player.LockstepInteractionTarget is uint used
                && LockstepInteractionActive(player, used)) return false;
            terminal = WalkOffNpcList(player);
            player.LockstepInteractionTarget = null;
            (int X, int Y) aim = (here.X + click.Dx, here.Y + click.Dy);
            player.LockstepUse = null;
            if (move)
            {
                player.LockstepSkill.Clear(finishChannel: true);
                player.LockstepHold.Press(aim, click.SkillId, click.Flags, (click.Dx, click.Dy));
                LockstepMoveInputOf(player).FreshPress = true;
            }
            else
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x018e skill 0x{click.SkillId:x4} at ({aim.X}, {aim.Y}), flags 0x{click.Flags:x4}, u8 {click.Extra}");
                ClearFreshLockstepMovePress(player);
                player.LockstepHold.Clear();
                // Delve Flare/Dynamite are built-in HUD skills, not gems: a lockstep client sends them as 0x018e
                // skill presses. Hand the new press to the owning module instead of queueing an unknown gem cast.
                if (click.SkillId is InstanceDelve.ThrowFlareSkillId or InstanceDelve.ThrowDynamiteSkillId)
                {
                    if ((click.Flags & InstanceTransfer.InitialPressFlag) != 0)
                        _ = AreaFrames.Start(() => GameEvents.RunLockstepBuiltinSkill(player, click.SkillId, aim.X, aim.Y));
                    // The Delve module answers with its own world records; there is no generic action echo to time.
                    return false;
                }
                if (player.ChannelSkill == click.SkillId && HeldLockstepAimedChannel(player))
                {
                    player.LockstepSkill.Retarget(null, aim);
                    player.LockstepChannelAimPending = true;
                    AimChannelTriggers(player, aim);
                }
                else player.LockstepSkill.Press(aim, null, click.SkillId, click.Flags, LockstepRepeats(player, click.SkillId));
            }
        }
        else if (id == InstanceProtocol.LockstepMoveUpdateId)
        {
            var (dx, dy) = InstanceProtocol.ReadLockstepMoveUpdate(bytes);
            bool holdActive = player.LockstepHold.Held || player.LockstepSkill.Held;
            // Both hold updates are no-ops while the button is up: no state changed, so do not mutate any state or
            // leave a pending telemetry wait for a response that will never come.
            if (!holdActive) return false;
            player.LockstepHold.Update((here.X + dx, here.Y + dy), (dx, dy));
            UpdateHeldChannelAim(player, (here.X + dx, here.Y + dy));
            return true;
        }
        else if (id == InstanceProtocol.LockstepMoveStopId)
        {
            ClearFreshLockstepMovePress(player);
            bool channelRelease = player.LockstepSkill.Channel is not null || LockstepPendingChannel(player);
            player.LockstepHold.Release();
            player.LockstepSkill.Release();
            // An active channel answers a release (0x1ae); a pending channel can still start and then answer, while a
            // held walk or non-channel skill release is unanswered.
            if (!channelRelease && !player.LockstepHold.Active && !player.LockstepSkill.Pending)
                player.Connection.Performance.CancelLockstepRequests(InstanceProtocol.LockstepMoveUpdateId);
            return channelRelease;
        }
        else if (id == InstanceProtocol.LockstepSkillStopId)
        {
            if (InstanceProtocol.ReadLockstepSkillStop(bytes) != player.LockstepSkill.Skill) return false;
            bool channelRelease = player.LockstepSkill.Channel is not null || LockstepPendingChannel(player);
            player.LockstepSkill.Release();
            if (!channelRelease && !player.LockstepHold.Active && !player.LockstepSkill.Pending)
                player.Connection.Performance.CancelLockstepRequests(InstanceProtocol.LockstepMoveUpdateId);
            return channelRelease;
        }
        else if (id == InstanceProtocol.LockstepUseOnObjectId)
        {
            var (target, skill, flags, _) = InstanceProtocol.ReadLockstepUseOnObject(bytes);
            skill = InteractionSkill(player, target, skill);
            if (skill == 0x266 && (flags & InstanceTransfer.InitialPressFlag) == 0
                && (player.LockstepUse?.TargetId == target || RepeatedInteraction(player, target))) return false;
            bool gemOrDefault = SkillsFor(player).IsGemSkill(skill) || skill == SkillCatalog.FirstSkillId;
            int effect = gemOrDefault && SkillsFor(player).IsGemSkill(skill)
                ? GemSkillEffects(player).FirstOrDefault(g => g.Id == skill).Effect : -1;
            var animated = gemOrDefault ? AnimatedCastDefinition(player, effect) : null;
            // Rejection checks happen before mutating lockstep holds/channels so a rejected use cannot queue an 0x1ae
            // (or clear an existing hold) while reporting no response.
            if (gemOrDefault && animated is not null && AnimatedGroundTargetHidden(player, target)) return false;
            var m = gemOrDefault ? player.Area.Monsters.GetValueOrDefault(target) : null;
            bool groundPlaceable = gemOrDefault
                && m is not { Hostile: true, Dead: false, OwnerId: null } && GroundPlaceableGemSkill(player, skill, target);
            (int X, int Y)? groundCell = null;
            (int X, int Y) aim = here;
            string? effectId = null;
            bool corpseRaise = false;
            (int X, int Y)? animatedAim = null;
            uint? pressedTarget = target;
            bool keepTarget = false;
            if (gemOrDefault)
            {
                if (groundPlaceable)
                {
                    if (ResolveObjectAimCell(player, target, m, AreaTime(player)) is not { } cell) return false;
                    groundCell = cell;
                }
                else
                {
                    animatedAim = animated is not null ? AnimatedObjectAim(player, animated, target) : null;
                    aim = m?.Walk.Position(AreaTime(player)) ?? animatedAim ?? here;
                    effectId = SkillsFor(player).EffectId(effect);
                    corpseRaise = CorpseRaiseEffect(effectId);
                    if (corpseRaise)
                    {
                        // A vanished monster target must not redirect Raise Spectre to a corpse at the caster's feet.
                        if (m is null && target >= SharedMonsterIds && SummonData.Find(effectId)?.Family == "Spectre") return false;
                        if (target != player.Id && m is { Dead: true })
                            keepTarget = true;
                        else
                        {
                            pressedTarget = null;
                            keepTarget = false;
                        }
                    }
                    else
                    {
                        keepTarget = animatedAim.HasValue || target != player.Id && m is (null or { Dead: true })
                            && (effectId is RavenousEffect || DetonateDeadEffect(effectId));
                    }
                }
            }
            terminal = WalkOffNpcList(player);
            player.LockstepInteractionTarget = null;
            ClearFreshLockstepMovePress(player);
            player.LockstepHold.Clear();
            player.LockstepSkill.Clear(finishChannel: true);
            if (gemOrDefault)
            {
                if (groundPlaceable)
                    player.LockstepSkill.Press(groundCell!.Value, null, skill, flags,
                        target != player.Id && LockstepRepeats(player, skill));
                else
                    player.LockstepSkill.Press(aim, pressedTarget, skill, flags,
                        (target != player.Id || SelfCastRepeats(player, skill)) && LockstepRepeats(player, skill),
                        keepObjectTarget: keepTarget);
            }
            else
            {
                player.LockstepUse = new(target, skill, 0, flags);
                if (skill == 0x266 && IsLockstepInteractable(player, target))
                    player.LockstepInteractionTarget = target;
            }
        }
        return true;
    }

    // Both ground-update forms change the same held aim. Release skills such as Scourge Arrow
    // consume their own aim before the next frame, while moving channels repath on the frame clock.
    static void UpdateHeldChannelAim(Player player, (int X, int Y) aim)
    {
        var hold = player.LockstepSkill;
        if (!hold.Held) return;
        hold.Update(aim);
        if (player.ChannelSkill == 0 || hold.Channel != player.ChannelSkillSequence) return;
        double now = AreaTime(player);
        player.LastChannelUpdateAt = now;
        if (HeldLockstepAimedChannel(player))
        {
            player.LockstepChannelAimPending = true;
            AimChannelTriggers(player, aim);
        }
        else ChannelAimedAt(player, aim.X, aim.Y, now);
    }

    static bool CorpseRaiseEffect(string? effect) => SummonData.Find(effect) is { Corpse: true };

    static bool IsLockstepInteractable(Player player, uint target)
    {
        lock (player.Npcs) if (player.Npcs.ContainsKey(target)) return true;
        if (player.Instance.Ground.Get(target) is not null) return true;
        if (target == player.StashObject || target == player.GuildStashObject || target == player.CraftingBenchObject) return true;
        if (player.Layout.Waypoint is not null && target == WaypointCatalog.ObjectId) return true;
        if (player.Layout.AreaTransitions.Any(t => t.Id == target)) return true;
        return player.QuestChests.ContainsKey(target) || CampaignChests.Contains(player, target);
    }

    static bool LockstepInteractionActive(Player player, uint target)
    {
        if (player.Instance.Ground.WasTaken(target)) return false;
        if (player.Instance.Ground.Get(target) is not null) return true;
        double now = player.Connection.LockstepFrame?.Start ?? AreaTime(player);
        return player.LockstepUse?.TargetId == target || player.Walk.Moving(now);
    }

    // A channelled skill starts once and runs until the release; anything else repeats while the button stays down.
    // A native channelled totem skill (Holy Flame Totem) is placed with a single cast by its owner, not channelled.
    // A skill cast on the player itself does not repeat while held (a buff or an aura would toggle again), except
    // Blade Vortex: a held key keeps adding blades at the cast rate, as in the original.
    static bool SelfCastRepeats(Player player, ushort skill) =>
        GemSkillEffects(player).FirstOrDefault(g => g.Id == skill) is { Name: not null } gem
        && IsBladeVortex(SkillsFor(player).EffectId(gem.Effect));

    static bool LockstepRepeats(Player player, ushort skill) =>
        !(GemSkillEffects(player).FirstOrDefault(g => g.Id == skill) is { Name: not null } gem
            && SkillsFor(player).IsChannelled(gem.Effect) && !IsTotemSkill(player, skill));

    // A pending, not-yet-started channelled skill still starts on a release and answers with 0x1ae.
    static bool LockstepPendingChannel(Player player) =>
        player.LockstepSkill.Pending && player.LockstepSkill.Skill != 0
        && !LockstepRepeats(player, player.LockstepSkill.Skill);

    static double LockstepScheduledAt(Player player, double fallback) =>
        player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame
            ? (player.LockstepActionScheduledAt >= frame.Start && player.LockstepActionScheduledAt <= frame.End
                ? player.LockstepActionScheduledAt : frame.Start)
            : fallback;

    sealed record LockstepMelee(AttackUseStart Use, ushort Skill, int Effect, double BusyUntil,
        SpawnedMonster? Target, SpawnedMonster.AreaBinding? Binding);

    // Walk-ups have already sent their start. Travel, channels, Vaal uses and projectiles
    // own their movement or commit their origin before the ordinary action echo.
    static LockstepMelee? PendingLockstepMelee(Player player, ushort skill, int effect, ushort flags,
        double at, SpawnedMonster? target = null)
    {
        if (!player.Connection.LockstepClient || (flags & 1) == 0) return null;
        var skills = SkillsFor(player);
        if (!skills.IsMelee(effect) || skills.IsChannelled(effect) || !AttackUsesWalkUp(player, effect)
            || IsTotemSkill(player, skill) || skills.VaalBudget(effect, 1) is not null) return null;
        return new(new(player.ActionCount, player.ProjectileEpoch, player.ActionInterruptionGeneration,
            player.Walk.TeleportCount, at), skill, effect, player.LockstepBusyUntil, target, target?.Binding);
    }

    static ((int X, int Y) From, (int X, int Y) Aim, double Start)? StopLockstepMeleeSkill(
        Player player, LockstepMelee melee, (int X, int Y) aim, CooldownUseTicket? ticket, Func<bool> acknowledge)
    {
        using var gate = ProjectileMutation(player, phase: "send");
        var pending = melee.Use;
        // An area change can reuse both the action number and the monster id.
        if (!player.ProjectileActive(pending.Epoch)) return null;
        double at = LockstepFrameStartOr(player, pending.At);
        var target = melee.Target;
        // The skill or its mana may have gone away while the start waited for the wire.
        // A use already paid on admission need not be affordable a second time.
        if (!PlayerActionCurrent(player, pending.Action)
            || player.ActionInterruptionGeneration != pending.Interruption
            || player.Walk.TeleportCount != pending.Teleports
            || target is not null && (target.Dead || target.Life == 0 || target.NonTargetable
                || !ReferenceEquals(target.Binding, melee.Binding))
            || !LockstepSkillCanStart(player, melee.Skill, out var effect, paid: ticket?.Paid is not null)
            || effect != melee.Effect || !acknowledge())
        {
            // A displacement can cancel the swing without replacing its hold.
            if (player.LockstepBusyUntil == melee.BusyUntil && player.LockstepBusyUntil > at)
                player.LockstepBusyUntil = at;
            return null;
        }
        var (from, start) = StopLockstepSwingLocked(player, at, pending.At, reserved: false);
        if (target is not null) aim = target.Walk.Position(at);
        player.Walk.Face(from, aim);
        if (ServerTrace.Move)
            Console.WriteLine($"[move-trace] melee skill=0x{melee.Skill:x4} action={pending.Action}"
                + $" admitted={pending.At:0.000} frame={at:0.000}"
                + $" start={start:0.000} from={from} aim={aim} target={target?.ObjectId ?? 0}");
        return (from, aim, start);
    }

    static ((int X, int Y) From, double Start)? StopLockstepDefaultAttack(Player player, int action, double admittedFrame)
    {
        using var gate = ProjectileMutation(player, phase: "send");
        if (!PlayerActionCurrent(player, action)) return null;
        double at = LockstepFrameStartOr(player, admittedFrame);
        return StopLockstepSwingLocked(player, at, admittedFrame, reserved: true);
    }

    // Stop the walk on the frame carrying the swing. Default attacks have reserved their attack time.
    // A melee gem reserves it in the cast pipeline after this echo, using the returned start.
    static ((int X, int Y) From, double Start) StopLockstepSwingLocked(
        Player player, double at, double admittedFrame, bool reserved)
    {
        StepWalkers(player, at);
        var from = player.Walk.Position(at);
        player.Walk.Cancel(at);
        double start = LockstepScheduledAt(player, at);
        double slip = start - player.LockstepActionScheduledAt;
        if (slip > 0 && player.LockstepActionScheduledAt >= admittedFrame)
        {
            player.LockstepBusyUntil += slip;
            if (reserved) player.NextAttackAt += slip;
            player.LockstepActionScheduledAt = start;
        }
        player.LockstepActionStartedAt = start;
        return (from, start);
    }

    internal static ushort NextLockstepSequence(Player player)
    {
        player.LockstepSequence = (ushort)((player.LockstepSequence + 1) & 0x7fff);
        return (ushort)(player.LockstepSequence | 0x8000);
    }

    // A Move can cancel at either end of a spell. A different spell can replace it only early; a held repeat waits.
    // <paramref name="forMove"/>: the caller is about to start a Move, which a totem placement's hold does not
    // refuse. The client's own move press is its word that its cast clip is over, so taking it cannot start a Move
    // the client is still standing through. The skill's own readiness keeps the strict hold, so a held key's repeat
    // does not take the frame the Move claims.
    public static bool LockstepPlayerFree(Player player, double at, bool forMove = false)
    {
        if (ShieldChargeTraveling(player, at) || VaalCycloneHolds(player, at) || VaalFlickerHolds(player, at)) return false;
        if (player.Walk.Slides && at < player.Walk.ArrivesAt) return false;
        if (!MeleeRepeatAllowsMove(player, at)) return false;
        if (at >= player.LockstepBusyUntil) return true;
        if (!player.Connection.LockstepClient) return false;
        // A totem placement's hold lets the client's own Move cut in once past its placement contact fraction,
        // while the skill's own hold stays strict. Any other busy extension (a pickup, a charge, a get-up) pushes
        // the busy time past the totem hold's own end.
        if (forMove && (MineThrowAllowsMove(player, at)
            || at < player.LockstepTotemHoldUntil && player.LockstepBusyUntil <= player.LockstepTotemHoldUntil + 1e-9))
            return true;
        if (player.LockstepCastWindow is not { } cast) return false;
        if (player.LockstepHold.Active)
            return cast.AllowsMove(at, earlyCancellation: (player.LockstepHold.Flags & 0x400) != 0);
        if (!player.LockstepSkill.Pending || (player.LockstepSkill.Flags & 0x400) == 0) return false;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == player.LockstepSkill.Skill);
        return gem.Name is not null && SkillsFor(player).IsSpell(gem.Effect) && !SkillsFor(player).IsAttack(gem.Effect)
            && cast.AllowsSkill(at, SkillsFor(player).ActionHash(gem.Effect));
    }

    // The frame pass: starts what the player's requests call for, if anything, at the frame's start. Blocked steps are
    // replayed first, so a walk stopped by a body counts as stopped in this frame. Sequences go up by one with the top bit
    // set (5 058 of 5 058 on GGG's server). A lockstep client's 0x1ab always starts an action, and puts the player on the
    // reported cell whatever the distance (0x141e95080), which is what keeps the two copies together.
    public static async Task StartLockstepActions(Player player, double frameStart)
    {
        using var frameStats = new PlayerStatScope(player);
        (int X, int Y) target = default, from = default;
        int action = 0;
        ushort sequence = 0, ended = 0;
        bool endedMovingChannel = false;
        (ushort Sequence, (int X, int Y) Aim)? channelAim = null;
        (int X, int Y)? channelLanding = null;
        bool skill = false, moveFromClient = false;
        int skillActionBefore = 0;
        double skillBusyBefore = 0, skillBusySet = 0, skillStartedBefore = 0, skillScheduledBefore = 0, skillTotemBefore = 0;
        double at;
        InstanceTransfer.UseSkillOnObject? use = null, staleUse = null;
        using (ProjectileMutation(player, phase: "lockstep"))
        {
            if (player.Closed || player.LeavingArea) { ClearLockstepPreFrames(player); LockstepBlinkFrames.Remove(player); return; }
            // What a dead player asked for dies with it: a skill kept for the revival moved it off its checkpoint.
            if (player.PlayerLife == 0)
            {
                EndShieldChargeIfInterrupted(player);
                ClearLockstepPreFrames(player);
                ClearFreshLockstepMovePress(player);
                player.LockstepHold.Clear();
                player.LockstepSkill.Clear();
                player.LockstepChannelAimPending = false;
                player.LockstepCastWindow = null;
                player.LockstepTotemHoldUntil = 0;
                player.LockstepActionStartedAt = 0;
                player.LockstepActionScheduledAt = 0;
                player.LockstepActionBackswingUntil = 0;
                player.LockstepActionBackswingSnapped = false;
                player.LockstepUse = null;
                ClipCombos.Remove(player);
                LockstepBlinkFrames.Remove(player);
                return;
            }
            // A predictive client keeps its own walk: the frame pass is a lockstep client's only.
            if (!player.Connection.LockstepClient) return;
            at = Math.Max(frameStart, player.ProjectileRuntime?.Runtime.Now / 120000d ?? 0);
            // Lying on the beach (WashedUp), whatever the client asks gets it up instead (0x141e9b860): the server starts
            // the get-up, never the walk or use asked for, and WakeUpOnBeach holds the player until its clip has played.
            if (LyingOnBeach(player) && (player.LockstepHold.Active || player.LockstepUse is not null || player.LockstepSkill.Pending))
            {
                ClearFreshLockstepMovePress(player);
                player.LockstepHold.Clear();
                player.LockstepSkill.Clear();
                player.LockstepUse = null;
                sequence = NextLockstepSequence(player);
            }
            StepWalkers(player, frameStart);
            await RunLockstepPreFrames(player, frameStart);
            ExpireVaalCyclone(player, frameStart);
            RecordLockstepTrail(player, frameStart);
            var channelAimAtRelease = player.LockstepSkill.Aim;
            if (player.LockstepSkill.ChannelReleased() is { } channel)
            {
                ended = channel;
                // A delayed release must not end a replacement channel or hold its owner.
                if (player.ChannelSkill == 0 || player.ChannelSkillSequence == channel)
                {
                    endedMovingChannel = player.ChannelMovement.Skill != 0 && player.ChannelMovement.Skill == player.ChannelSkill;
                    bool releaseBlocked = PlayerActionBlocked(player, at, at);
                    // The client's last tick before the 0x1ae may have laid a path, which the stop's own tick still walks.
                    if (endedMovingChannel && !releaseBlocked) RepathLockstepCyclone(player, frameStart);
                    if (player.LockstepChannelAimPending)
                    {
                        AimChargedDash(player, channelAimAtRelease, at);
                        AimBladeFlurry(player, channelAimAtRelease);
                        AimDivineIre(player, channelAimAtRelease);
                        AimStormbind(player, channelAimAtRelease);
                        AimPulseChannel(player, channelAimAtRelease);
                    }
                    player.LockstepChannelAimPending = false;
                    channelLanding = EndChannel(player, at);
                    if (endedMovingChannel && !releaseBlocked) HoldForChannelEndClip(player, frameStart);
                }
            }
            else if (HeldLockstepAimedChannel(player) && !PlayerActionBlocked(player, at, at))
            {
                var aim = player.LockstepSkill.Aim;
                bool movingWalk = player.ChannelMovement.Skill != 0
                    && player.ChannelMovement.Skill == player.ChannelSkill;
                if (movingWalk)
                {
                    // The path due now is the one the client's last tick laid, so it goes before this frame's 0x01ad.
                    RepathLockstepCyclone(player, frameStart);
                    if (player.LockstepChannelAimPending && player.LastLockstepChannelSentAim != aim)
                    {
                        AimChannelTriggers(player, aim);
                        channelAim = (player.ChannelSkillSequence, aim);
                        player.LastLockstepChannelSentAim = aim;
                    }
                    player.LockstepChannelAimPending = false;
                }
                else if (player.LockstepChannelAimPending)
                {
                    if (player.LastLockstepChannelAim is { } last && aim == last.Aim)
                        player.LockstepChannelAimPending = false;
                    else if (player.LastLockstepChannelAim is not { } previous || at - previous.At >= StationaryChannelAimInterval - 1e-9)
                    {
                        ChannelAimedAt(player, aim.X, aim.Y, at);
                        player.LastLockstepChannelAim = (aim, at);
                        player.LockstepChannelAimPending = false;
                        channelAim = (player.ChannelSkillSequence, aim);
                        player.LastLockstepChannelSentAim = aim;
                    }
                }
            }
            // Readiness belongs to the client's frame. Projectile time may already be ahead of it; using that
            // clock can start a Move before pickup completion, whose cleanup then discards the new path.
            double frameLen = FrameMs / 1000.0;
            double frameEnd = player.Connection.LockstepFrame?.End ?? (frameStart + frameLen);
            double queueHorizon = frameEnd - 1e-4;
            // Readiness belongs to the skill: a totem placement's hold still paces a held key's repeat and the
            // object use. A Move taken inside that hold does not end it, so the next cast still waits for the
            // client's own cadence.
            bool free = LockstepPlayerFree(player, frameStart);
            bool moveFree = free || LockstepPlayerFree(player, frameStart, forMove: true);
            // Client AnimationController::AdvanceClip (0x141dbf670) carries exact leftover frame dt into the next action
            // when a 0x01ab is pre-queued in Actor +0x1c0 before the running clip ends mid-frame, while Actor +0x29c
            // enforces at most one 0x01ab start per 33 ms tick (30.303 actions/s). Only early-queue once the previous
            // action has actually begun (frameStart >= LockstepActionStartedAt) so +0x1c0 is never overwritten.
            bool canQueueSkill = !free && !ShieldChargeTraveling(player, frameStart)
                && !VaalCycloneHolds(player, frameStart) && !VaalFlickerHolds(player, frameStart)
                && (!player.Walk.Slides || frameStart >= player.Walk.ArrivesAt)
                && frameStart >= player.LockstepActionStartedAt - 1e-9
                && player.LockstepBusyUntil <= queueHorizon
                && player.LockstepActionBackswingUntil <= queueHorizon;
            if (!endedMovingChannel && (free || canQueueSkill || moveFree) && !PlayerActionBlocked(player, frameStart, frameStart))
            {
                // A running channel cannot start again, but a vanished object target still needs cleanup.
                // Share the linked-skill scan with the hold calculation for the action admitted this frame.
                bool skillCandidate = (free || canQueueSkill) && player.LockstepSkill.Active;
                bool cannotPreQueue = skillCandidate && player.LockstepSkill.Channel is null
                    && LockstepSkillCannotPreQueue(player, player.LockstepSkill.Skill);
                // Actor+0x29c would still queue a teleport within 30 ms of the previous action.
                bool skillFree = skillCandidate && (!cannotPreQueue
                    || free && frameStart - player.LockstepActionStartedAt >= 0.030 - 1e-9);
                // Only the skill's own readiness reaches the target and pending-request clean-up below: a Move taken
                // inside a totem placement's hold does not touch the held skill's request.
                if (skillFree && player.LockstepSkill is { Active: true, Target: { } aimedAt } request && aimedAt != player.Id
                    && !(player.Area.Monsters.TryGetValue(aimedAt, out var m) && !m.Dead && m.Life > 0)
                    && LivePlayerLinkTarget(player, aimedAt, request.Skill) is null)
                {
                    if (!request.KeepObjectTarget) request.LoseTarget();
                    else if (m is null || m.CorpseConsumed)
                    {
                        int heldEffect = GemSkillEffects(player).FirstOrDefault(g => g.Id == request.Skill).Effect;
                        if (AnimatedCastDefinition(player, heldEffect) is not { } animated
                            || AnimatedObjectAim(player, animated, aimedAt) is null)
                            request.Clear(finishChannel: true);
                    }
                }
                // Actor's gate (0x141e941a0 -> 0x141e9479e / 0x141e947aa) lets only Move (0x2909 / 0xc266) cut in after
                // an attack's contact or while its cancelled backswing lockout (+0x2a0) runs; non-Move uses (object
                // pickups, spells, attacks) wait for the action to finish (NextAttackAt / LockstepActionBackswingUntil).
                bool attackReadyForUse = frameStart + 1e-9 >= player.NextAttackAt
                    && frameStart + 1e-9 >= player.LockstepActionBackswingUntil;
                bool earlySkillCancel = free && player.LockstepCastWindow is { } cw
                    && frameStart < cw.Start + cw.Duration;
                int? effect = null;
                bool canStartSkill = skillFree && player.LockstepSkill is { Active: true, Channel: null }
                    && LockstepSkillCanStart(player, player.LockstepSkill.Skill, out effect);
                // Due consumes a released tap. Leave it queued until the frame containing the next leap.
                double leapRepeatAt = LockstepLeapRepeatAt(player, effect, frameStart);
                double skillCutoff = cannotPreQueue ? frameStart + 1e-9 : queueHorizon;
                bool attackReadyForSkill = leapRepeatAt <= skillCutoff && (earlySkillCancel
                    || player.NextAttackAt <= skillCutoff && player.LockstepActionBackswingUntil <= skillCutoff);
                if (skillFree && !canStartSkill && player.LockstepSkill.Pending)
                {
                    bool targeted = player.LockstepSkill.Target is not null;
                    player.LockstepSkill.ClearPending();
                    // Rejected taps (including Dash) emit no action echo.
                    if (ConnectionPerformance.TraceLockstep)
                    {
                        if (targeted)
                            player.Connection.Performance.CancelLockstepRequests(InstanceProtocol.LockstepUseOnObjectId);
                        else
                        {
                            player.Connection.Performance.CancelLockstepRequests(InstanceProtocol.LockstepMoveStartId);
                            player.Connection.Performance.CancelLockstepRequests(InstanceProtocol.LockstepMoveUpdateId);
                        }
                    }
                }
                // Pinned (a spike trap's risen spikes: Pins.cs): no walk starts, and a use waits, as it walks up.
                bool pinned = Pinned(player, at);
                if (free && !pinned && attackReadyForUse && player.LockstepUse is { } candidate
                    && candidate.SkillId == 0x266 && player.Instance.Ground.WasTaken(candidate.TargetId))
                {
                    player.LockstepUse = null;
                    staleUse = candidate;
                }
                if (free && !pinned && attackReadyForUse && player.LockstepUse is { } object_)
                {
                    player.LockstepCastWindow = null;
                    player.LockstepUse = null;
                    use = object_;
                    from = player.Walk.Position(frameStart);
                    sequence = NextLockstepSequence(player);
                }
                else if (canStartSkill && attackReadyForSkill
                    && player.LockstepSkill.Due(skillFree, repeat: player.LockstepAttack is null))
                {
                    skill = true;
                    sequence = NextLockstepSequence(player);
                    skillActionBefore = player.ActionCount;
                    skillBusyBefore = player.LockstepBusyUntil;
                    skillStartedBefore = player.LockstepActionStartedAt;
                    skillScheduledBefore = player.LockstepActionScheduledAt;
                    skillTotemBefore = player.LockstepTotemHoldUntil;
                    HoldLockstepSkill(player, sequence, frameStart, at, player.LockstepSkill.Aim, player.LockstepSkill.Flags, cannotPreQueue);
                    skillBusySet = player.LockstepBusyUntil;
                }
                else if (moveFree && !pinned
                    // Both held and fresh Moves defer 1 frame after a blink so 0x01ce executes from the pre-blink
                    // cell; RefreshBlinkOnMove runs on the deferred Move frame.
                    && !(LockstepBlinkFrames.TryGetValue(player, out var blinkFrame)
                        && ReferenceEquals(blinkFrame.Area, player.Area)
                        && blinkFrame.Frame == player.Connection.ServerFrame)
                    && LockstepMoveDue(player, frameStart) is { } due)
                {
                    target = due;
                    bool cancelsMineThrow = MineThrowAllowsMove(player, frameStart);
                    moveFromClient = StrikeRunning(player, frameStart);
                    EndShieldChargeIfInterrupted(player);
                    CancelMeleeRepeats(player, at);
                    action = BumpPlayerAction(player);
                    SetChannelSkill(player, 0, at);
                    // Cutting a swing or late cast with Move leaves its remainder in Actor +0x2a0 (07 §6).
                    // CancelMeleeRepeats kept just the current swing. An uninterrupted clip can still pre-queue.
                    double backswingEnd = player.NextAttackAt;
                    if (player.LockstepCastWindow is { } cast && frameStart >= cast.Start + cast.LateFrom)
                        backswingEnd = Math.Max(backswingEnd, cast.Start + cast.Duration);
                    if (backswingEnd > frameStart && backswingEnd > player.LockstepActionBackswingUntil)
                    {
                        player.LockstepActionBackswingUntil = backswingEnd;
                        player.LockstepActionBackswingSnapped = false;
                    }
                    // Actor's gate reads +0x2a0 before its tick runs it down, so what waits for it starts with the first
                    // frame that begins after it, where an action queued behind a whole clip starts inside the clip's last.
                    if (!player.LockstepActionBackswingSnapped && player.LockstepActionBackswingUntil > frameStart)
                    {
                        player.LockstepActionBackswingUntil = frameStart + frameLen
                            * Math.Ceiling((player.LockstepActionBackswingUntil - frameStart) / frameLen - 1e-6);
                        player.LockstepActionBackswingSnapped = true;
                    }
                    player.LockstepCastWindow = null;
                    // A Move taken inside a totem placement's hold does not end that hold: the next cast still
                    // waits for the client's own cadence, so the held key cannot repeat on the next frame and stop
                    // the walk again at once.
                    if (free || cancelsMineThrow) player.LockstepBusyUntil = frameStart;
                    sequence = NextLockstepSequence(player);
                }
            }
        }
        if (sequence != 0 && LyingOnBeach(player))
        {
            await WakeUpOnBeach(player, null, sequence, 0, at);
            return;
        }
        // GGG ends a channel with 0x1ae on the release (35 ms later).
        if (ended != 0) await SendWorldRecord(player, player.Id, ChannelFinishedRecord(player, ended, channelLanding), $"0x01ae channel 0x{ended:x4} ended");
        if (channelAim is { } aimed) await SendChannelAim(player, aimed.Sequence, aimed.Aim);
        if (staleUse is not null) _ = OnUseObject(player, staleUse, at);
        if (sequence == 0) return;
        if (skill) StartLockstepSkill(player, sequence, at, skillActionBefore, skillBusyBefore, skillBusySet, skillStartedBefore, skillScheduledBefore, skillTotemBefore);
        else if (use is not null)
        {
            // The client walks up on this 0x1ab, where a predictive client starts by itself; the server's use goes on as
            // ever from here, its own walk included. Place from at the send gate so it matches the frame's start.
            await SendWorldRecord(player, player.Id, [], $"0x01ab lockstep use of object 0x{use.TargetId:x}", atGate: () =>
            {
                using (ProjectileMutation(player, phase: "send"))
                {
                    double gateAt = player.Connection.LockstepFrame?.Start ?? frameStart;
                    StepWalkers(player, gateAt);
                    from = player.Walk.Position(gateAt);
                    return LockstepObjectStart(player.Id, from, use, sequence);
                }
            });
            _ = OnUseObject(player, use with { Sequence = sequence, Started = true }, at);
        }
        else
        {
            bool moved = false;
            await SendWorldRecord(player, player.Id, [], $"0x01ab lockstep walk to ({target.X}, {target.Y})",
                atGate: () =>
                {
                    using (ProjectileMutation(player, phase: "send"))
                    {
                        if (!PlayerActionCurrent(player, action)) return null;
                        double gateAt = player.Connection.LockstepFrame?.Start ?? frameStart;
                        StepWalkers(player, gateAt);
                        if (PlaceLockstepPlayerMove(player, target, gateAt, moveFromClient) is not { } placed) return null;
                        from = placed;
                        moved = true;
                        player.LockstepActionStartedAt = gateAt;
                        RefreshBlinkOnMove(player);
                        player.Connection.Performance.LockstepMove(player.Connection.ServerFrame, sequence, from, target);
                        return LockstepActionStart(player, from, target, sequence);
                    }
                },
                still: () => PlayerActionCurrent(player, action));
            if (moved) await CloseInteractionsIfMovingAway(player, target, AreaTime(player));
        }
    }

    // A finished Cyclone goes on as the rig's ChannelEnd clip at its natural pace (0.208 s for the Witch, Duelist and
    // Templar, 0.166 s for the rest; attack speed does not scale it). Actor's gate (0x141e941a0) lets a Move cut it, and
    // queues any other action to its end. Live 2026-12-22: the next Cyclone's 0x01ab came a frame after the 0x01ae, the
    // client started it five frames later, and its walk trailed the server's by up to 18 cells.
    static void HoldForChannelEndClip(Player player, double frameStart)
    {
        string fallbackAo = PlayerAnimatedObject(player);
        string ao = WornMorph(player)?.Model ?? fallbackAo;
        var weapon = AnimationWeaponProfileFor(player);
        var clip = Animations.ActionClip(ao, weapon, "ChannelEnd", 0)
            ?? (ao != fallbackAo ? Animations.ActionClip(fallbackAo, weapon, "ChannelEnd", 0) : null);
        if (clip is { } found)
        {
            double end = frameStart + found.LengthMs / 1000.0;
            if (end > player.LockstepActionBackswingUntil)
            {
                player.LockstepActionBackswingUntil = end;
                player.LockstepActionBackswingSnapped = false;
            }
        }
    }

    // CycloneChannelled::Tick (0x141d47910) counts 0.1 s down from zero, so it paths (0x141d47c60) in the action's first
    // tick and every 100 ms after, a fixed cursor cell included: speed tiers and the deadzone change on the way. The Actor
    // ticks after Positioned has walked the frame, so a path laid in frame N takes its first step in N + 1. The server
    // lays it at the start of N + 1, toward the target the client had in N (the 0x01ab's, then each 0x01ad's).
    // Live 2026-12-22: laid at the start of N, the server led by a frame through the whole channel, and the first Move
    // after it put the client 1-2 cells forward.
    static void RepathLockstepCyclone(Player player, double frameStart)
    {
        if (player.LastLockstepChannelAim is not { } last || frameStart - last.At < CycloneRepathInterval - 1e-9) return;
        var aim = player.LastLockstepChannelSentAim ?? last.Aim;
        ChannelAimedAt(player, aim.X, aim.Y, frameStart);
        player.LastLockstepChannelAim = (aim, last.At
            + Math.Floor((frameStart - last.At + 1e-9) / CycloneRepathInterval) * CycloneRepathInterval);
    }

    // The estimate runs ahead of the client -- a round trip and the client's two frames (LockstepClientCell) -- and an
    // action's 0x1ab puts the client on its cell pair at any distance, so a pair taken from the estimate moves him. So
    // an attack (on a monster or on the ground) always starts from the cell the client stands on. A Move does so only
    // while a strike's walk-up or the busy time of the last action (LockstepBusyUntil: a swing, a cast, a pickup, a
    // hit's recovery) still runs (in a live move -> strike -> move chain the walk started at the strike's walk-up goal
    // while the client stood elsewhere); after a plain walk it is left on the estimate: the client keeps its own cell
    // through a walk (it takes a Move only from 3 cells away).
    public static bool StrikeRunning(Player player, double at) =>
        player.LockstepAttack is { Open: true } || at < player.LockstepBusyUntil;

    // Puts the server's copy of the player on the client's cell (LockstepClientCell) before an action is placed from it,
    // and returns that cell. A correction of the estimate, not a displacement: it is not counted as a teleport
    // (PlayerWalk.Place), so Intensity and Momentum keep their stacks. Under conn.Monsters.
    public static (int X, int Y) PlaceEstimateOnClient(Player player, double at)
    {
        var client = LockstepClientCell(player, at);
        if (client != player.Walk.Position(at)) player.Walk.Place(client.X, client.Y, at);
        return client;
    }

    // A player Move due at `at`: placed from the walker's frame-start cell (matching how the lockstep client applies
    // S→C 0x01ab at the start of frame N after stepping frames 0..N-1 from the TCP stream; rewinding `from` to
    // LockstepClientCell rubberbands the client backward by RTT + 2 frames). The client admits a Move by vtable slot
    // +0x130 (0x141949a20): dx*dx + dy*dy >= 9 from the walker's own cell.
    public static (int X, int Y)? PlaceLockstepPlayerMove(Player player, (int X, int Y) target, double at, bool fromClient = false)
    {
        var here = player.Walk.Position(at);
        if (!LockstepTakesMove(here, target)) return null;
        return player.Walk.Order(target.X, target.Y, at);
    }

    // GGG's player tick starts a held Move every two frames (~66 ms) while walking, whether or not a new 0x192 came.
    static readonly double LockstepHeldMoveTickSeconds = 2 * FrameMs / 1000.0;

    sealed class LockstepMoveInput
    {
        // The pending Move request is a fresh 0x18e click (echoes at the next frame start), not a 0x192 update.
        public bool FreshPress;
    }
    static readonly Store<Player, LockstepMoveInput> LockstepMoveInputs = new();
    static LockstepMoveInput LockstepMoveInputOf(Player player) => LockstepMoveInputs.GetValue(player, static _ => new());
    static void ClearFreshLockstepMovePress(Player player)
    {
        if (LockstepMoveInputs.TryGetValue(player, out var input)) input.FreshPress = false;
    }

    static bool LockstepHeldDirection((int Dx, int Dy) off) => (long)off.Dx * off.Dx + (long)off.Dy * off.Dy >= 4;

    static double CloseHeldMoveMinDist(Player player) => Math.Clamp(player.Walk.Speed * 0.11, 4.0, 8.0);

    static (int X, int Y) ExtendCloseHeldMove(Player player, (int X, int Y) here, (int Dx, int Dy) off)
    {
        // A 2-4 cell target finishes in 50-100 ms (faster than the 69-99 ms 0x0192 cadence) and would either stall on
        // the client or trigger 33 ms 0x01ab integer-cell snaps. Scale close held offsets along their exact direction
        // to ~110 ms of travel (4-8 cells) so walks stay smooth at the normal 0x0192 cadence with minimal overshoot.
        double dist = Math.Sqrt((long)off.Dx * off.Dx + (long)off.Dy * off.Dy);
        double minDist = CloseHeldMoveMinDist(player);
        if (dist >= minDist) return (here.X + off.Dx, here.Y + off.Dy);
        double scale = minDist / dist;
        return (here.X + (int)Math.Round(off.Dx * scale), here.Y + (int)Math.Round(off.Dy * scale));
    }

    /// <summary>
    /// Chooses the lockstep Move target due at <paramref name="frameStart"/>. While held, stops cleanly on the
    /// character's feet (<c>|offset| &lt; 2</c>), extends very close offsets along their exact direction so walks last
    /// across the 2-frame player tick without 33 ms integer-cell snaps or stutters, and projects forward when lagged
    /// <see cref="LockstepClientCell"/> lands shorter than <c>|offset|</c> or behind <c>here</c>. A held walk starts
    /// its next Move on the 2-frame tick (~66 ms) whether or not a fresh <c>0x0192</c> arrived: updates only move the
    /// target (and a held walk blocked from stepping is retried every frame). A fresh <c>0x18e</c> click bypasses the
    /// tick wait and starts at the next frame start.
    /// </summary>
    public static (int X, int Y)? LockstepMoveDue(Player player, double frameStart)
    {
        var here = player.Walk.Position(frameStart);
        bool walking = player.Walk.Moving(frameStart);
        bool held = player.LockstepHold.Held;
        var input = LockstepMoveInputs.TryGetValue(player, out var state) ? state : null;
        bool freshPress = input?.FreshPress == true;
        double nextHeldTick = player.LockstepActionStartedAt + LockstepHeldMoveTickSeconds;
        // A fresh 0x18e click answers at the next frame start (07 §6), even while a held walk is active. A 0x192
        // update on a walking held Move waits for the next 2-frame tick instead of echoing a frame after the last
        // start (retail held Move echo intervals are all ~2 frames, p5 58 ms).
        if (walking && held && !freshPress && frameStart < nextHeldTick - 1e-6) return null;
        if (player.LockstepHold.Due(walking, here) is { } due)
        {
            if (freshPress && input is not null) input.FreshPress = false;
            if (held && player.LockstepHold.Offset is { } off)
            {
                if (!LockstepHeldDirection(off)) return null;
                double minDist = CloseHeldMoveMinDist(player);
                long dx = due.X - here.X, dy = due.Y - here.Y;
                long dot = dx * off.Dx + dy * off.Dy;
                long dueDist2 = dx * dx + dy * dy;
                long offDist2 = (long)off.Dx * off.Dx + (long)off.Dy * off.Dy;
                if (dot > 0 && LockstepTakesMove(here, due) && dueDist2 >= offDist2 && dueDist2 >= minDist * minDist)
                    return due;
                var projected = ExtendCloseHeldMove(player, here, off);
                player.LockstepHold.SetTarget(projected);
                return projected;
            }
            return LockstepTakesMove(here, due) ? due : null;
        }
        // No fresh 0x192: the player tick still restarts the held walk on its 2-frame tick with the latest cursor
        // offset (retail sends those continuation echoes too, ~one per 0x192 while walking).
        if (walking && held && player.LockstepHold.Offset is { } heldOff && LockstepHeldDirection(heldOff))
        {
            var projected = ExtendCloseHeldMove(player, here, heldOff);
            player.LockstepHold.SetTarget(projected);
            return projected;
        }
        return null;
    }

    // A skill asked on a monster: GGG answers the request with the action's start in the next frame, from the player's
    // cell and aimed at the monster (0x18f gets its 0x1ab with flag 0x80 and the target 36 to 54 ms later), and the client's
    // own action walks up and swings when it gets there, as a monster's chase does; a held skill then repeats once per
    // action. A predictive client starts the walk-up itself and only hears the swing. So on a lockstep client the start
    // goes out now, and its walk-up is the client's: placed where the 0x1ab goes out (LockstepAttackAtGate) and run by the
    // step pass (StepFrames), which ends it in the swing the client's own goal test starts (LockstepAttack.Decided), with
    // no second 0x1ab. Null when the client is not in lockstep: the swing says it, as before.
    public static async Task<LockstepAttack?> LockstepAttackStart(Player player, InstanceTransfer.UseSkillOnObject use, SpawnedMonster m, SkillCatalog.Unarmed weapon, int precision,
        int action, string what)
    {
        if (!player.Connection.LockstepClient) return null;
        LockstepAttack attack;
        player.LockstepAttack?.Fails();
        player.LockstepAttack = attack = new(action, use.TargetId, m, WalkUpRange(weapon), m.StopRange - 2, precision,
            () => LockstepAttackCutIn(player, use.SkillId, use.Sequence))
        {
            InPlace = (use.Flags & 1) != 0,
            AttackSeconds = () => LockstepAttackSeconds(player, use.SkillId, use.Sequence),
        };
        await SendWorldRecord(player, player.Id, [], $"0x01ab lockstep {what} 0x{use.SkillId:x4} on 0x{use.TargetId:x}",
            atGate: () =>
            {
                using (ProjectileMutation(player, phase: "send")) return LockstepAttackAtGate(player, attack, use);
            });
        // Never placed (the gate dropped it): nothing walks up. Decided already, this changes nothing.
        if (!attack.Open) attack.Fails();
        return attack;
    }

    // A connection can retain its last Lockstep frame after switching modes. Predictive already
    // steps the approach in the click frame. From a stand, allow that frame's movement without
    // rewinding a previous walk. Only the approach gets this time, never the attack or cooldown.
    static double WalkUpStart(Player player, double requestedAt)
    {
        if (player.Connection.LockstepClient) return player.Connection.LockstepFrame?.Start ?? ProjectileWorldTime(player);
        double stopped = player.Walk.ArrivesAt;
        return stopped >= requestedAt ? requestedAt : Math.Max(stopped, requestedAt - Program.FrameMs / 1000d);
    }

    // The attack's 0x1ab at its send gate. The client applies it at the start of the frame being sent, so its walk-up is
    // placed there, after the steps the walk the client still runs takes before it (StepWalkers), from the cell they leave
    // the player on, as a monster's order is (LockstepOrderFrom; 1 446 of 1 447 traced setups of the player's actions came
    // in the frame of an order's apply). Null, and the attack failed, when another action replaced it. Under conn.Monsters.
    public static byte[]? LockstepAttackAtGate(Player player, LockstepAttack attack, InstanceTransfer.UseSkillOnObject use,
        double requestedAt = 0)
    {
        if (player.LockstepAttack != attack || !PlayerActionCurrent(player, attack.Action)
            || !LockstepSkillCanStart(player, use.SkillId))
        {
            attack.Fails();
            return null;
        }
        double at = WalkUpStart(player, requestedAt);
        StepWalkers(player, at);
        var (here, aim) = PlaceLockstepAttack(player, attack, at);
        string walkUp = attack.Open ? $"walks up to ({player.Walk.Destination.X}, {player.Walk.Destination.Y})"
            : attack.Decided.Result is null ? "no path" : "swings at once";
        if (player.Connection.LockstepClient)
            player.Connection.Performance.Count(attack.Open ? "lockstep use walks up" : attack.Decided.Result is null ? "lockstep use no path" : "lockstep use swings at once");
        string mode = player.Connection.LockstepClient ? "lockstep" : "predictive";
        Console.WriteLine($"[gateway] {player.Connection.Remote} {mode} skill 0x{use.SkillId:x4} seq 0x{use.Sequence:x4} on 0x{use.TargetId:x} at {at:0.000}: " +
            $"player ({here.X}, {here.Y}), monster ({aim.X}, {aim.Y}), distance {Dist(here, aim):0.0}, reach {attack.Reach} + {attack.Tolerance}; {walkUp}");
        return InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, aim.X, aim.Y, use.SkillId, use.Sequence, use.Flags,
            targetObjectId: use.TargetId);
    }

    // The attack's MoveTo placed at a lockstep frame's start `at`, toward the monster's own cell (0x14123f9c0), which the
    // apply reads before any object ticks. MoveTo tests its goal where the player stands first (0x141e81c20 →
    // 0x141e81950): met, the swing begins in this frame, from where the frame's steps leave a walking player
    // (0x141e82310 → 0x141e38420 tests that same cell, then stops after the steps, even when they carry him out of reach);
    // nothing found ends the action (0x141e82010 → 0x141e82310); else the step pass runs the walk-up. Under conn.Monsters.
    // Flag 0x0001 is attack in place: the client sets it on its request (0x1401214f0: the attack-in-place key, a skill
    // set to always attack in place, or a use the input handler goes on with) and the 0x1ab echoes it. The Actor's start
    // then asks MoveTo for the actor's own cell, ranges 0 (0x141e95400), instead of the target with the weapon's range:
    // in goal at once whatever the distance, so the walk under way ends with the stop that waits for the tick and the
    // swing begins in this frame from where its steps leave the player. The hit asks the reach as ever. Live 2026-11-10:
    // after such a request 27 cells from the monster the client's player took the frame's step and stood through the
    // swing, while an estimate that walked up went 11 cells on and its next order put the client's player there.
    public static ((int X, int Y) Here, (int X, int Y) Aim) PlaceLockstepAttack(Player player, LockstepAttack attack, double at)
    {
        if (player.Connection.LockstepClient) player.LockstepActionStartedAt = at;
        var aim = attack.AimAt(at);
        if (attack.InPlace)
        {
            var stand = player.Walk.Position(at);
            player.Walk.Cancel(at);
            attack.TimerFrom = at;
            LockstepAttackSwings(player, attack, at, player.Connection.LockstepFrame?.End ?? at);
            return (stand, aim);
        }
        var here = player.Walk.Approach(aim.X, aim.Y, attack.Reach, at, attack.Tolerance, attack.Precision, attack.WalkGrid).Here;
        attack.TimerFrom = at;
        if (player.Walk.InReachOf(here, aim, attack.Reach, attack.Tolerance))
            LockstepAttackSwings(player, attack, at, player.Connection.LockstepFrame?.End ?? at);
        else if (player.Walk.Reached && !player.Walk.ReachedGoal) attack.Fails();
        else attack.Open = true;
        return (here, aim);
    }

    // A spell's hold from its start: until the client lets a Move cut it short (its cast window, or Flame Dash's skipped
    // start-up). HoldLockstepSkill's, and a walked-up spell's from where it arrives (StartGroundSpellWalkUp).
    static void HoldLockstepSpell(Player player, ushort skill, int effect, ushort sequence, double start, double hold)
    {
        player.LockstepTotemHoldUntil = 0;
        if (LockstepSkippedCast(player, skill, effect, sequence, start, hold) is { } skipped)
        {
            player.LockstepBusyUntil = start + skipped.Hold;
            player.LockstepCastWindow = skipped.Window;
        }
        else
        {
            player.LockstepBusyUntil = start + hold;
            player.LockstepCastWindow = LockstepSpellMoveWindow(player, skill, effect, start, hold);
        }
    }

    // A spell used at a point beyond its class's distance without flag 0x0001 walks up first, as an attack does: the
    // Actor's start (0x141e95400) gives every action MoveTo with its class's +0x168 less one (ActionClasses
    // SpellActionDistance) and tests it with the action's precision, +0x170, which is 1 for these classes (0x1400ed220).
    // Live 2026-12-08: a Flame Dash 70 cells off with "Always Attack Without Moving" off walked toward the point while the
    // server dashed at once, 100 cells apart. The walk-up's max range, or null when the spell is cast where the player
    // stands. A projectile spell's precision is its projectile's collision radius + 2 (0x141ba6fd0), clamped to 1..5 by
    // the reach test (0x141e819df), as ProjectileApproach's. Channels, instants, totems, traps and mines are not walked.
    // Shield Charge walks up too (its class, NewNewShieldCharge: +0x168 0x1413c9030 = the charge's maximum distance, 14
    // while its +0x2d0 is below +0x2d4; +0x170 0x141248740 = the player's size + 1; +0x178 0x1400ed720 = 0, its line on
    // the walk grid; +0x180 0x1419429e0 at a point = 1 when its +0x188, 0x1419ffd70, finds the aim's walk value at least
    // 1, else -1): in range with a line the player can stand on to within two cells of an aim on the ground, in range
    // alone for one in a wall (the charge then stops at the wall), else it walks to such a cell first. Live 2026-12-08: a charge 92 cells off walked 20 cells and charged
    // 74; one at 65 cells with a bonfire on its line walked 18 cells aside and charged past it, while the server charged
    // at once into the bonfire and stopped there. Live, the same day: charges aimed into a wall went at once (tolerance -1).
    public readonly record struct LockstepWalkUp(int Reach, int Precision, int Tolerance, bool WalkGrid, bool Charge);

    static LockstepWalkUp? LockstepSpellWalksUp(Player player, ushort skill, ushort flags, (int X, int Y) aim,
        double at)
    {
        if (!player.Connection.LockstepClient || (flags & 1) != 0) return null;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skill);
        if (gem.Name is null) return null;
        var skills = SkillsFor(player);
        // QuickDodge resolves a fixed offset from the actor, including when aimed across a gap.
        if (IsDashEffect(skills.EffectId(gem.Effect))) return null;
        if (ShieldChargeBonusPct(player, skill, gem.Effect) != 0)
            return ChargeApproach(player, skill, aim, at);
        if (!skills.IsSpell(gem.Effect) || skills.IsAttack(gem.Effect) || skills.IsChannelled(gem.Effect)
            || skills.IsInstant(gem.Effect) || IsTotemSkill(player, skill)
            || PlacedKind(SupportedSkill(player, skill)) is not { Trap: false, Mine: false }) return null;
        var stats = SupportedStats(player, skill);
        int spellDistance = ActionClasses.SpellActionDistance(gem.Effect, key => stats.GetValueOrDefault(key));
        if (spellDistance <= 0) spellDistance = ActionClasses.DefaultSpellActionDistance(key => stats.GetValueOrDefault(key));
        int reach = Math.Max(spellDistance, 1) - 1;
        int precision = 1;
        if (skills.IsProjectile(gem.Effect))
        {
            int variation = ProjectileApproachArt(player, skills, skill, gem.Effect, stats);
            precision = (skills.SkillArtProjectile(gem.Effect, 0, variation) ?? skills.SkillArtProjectile(gem.Effect))
                is { } art ? Math.Clamp(art.CollisionRadius + 2, 1, 5) : 3;
        }
        return GameServer.Core.World.ClientPathfinder.InReach(player.Walk.Position(at), aim, 0, reach, -1, player.Layout.Sight,
            precision) ? null : new(reach, precision, -1, WalkGrid: false, Charge: false);
    }

    public static bool LockstepGroundAttack(Player player, ushort skill, ushort flags)
    {
        if ((flags & 1) != 0) return false;
        if (skill == SkillCatalog.FirstSkillId) return true;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skill);
        return gem.Name is not null && !IsTotemSkill(player, skill) && !SkillsFor(player).IsChannelled(gem.Effect)
            && SkillsFor(player).IsAttack(gem.Effect) && GroundAttackUsesWalkUp(player, gem.Effect)
            && PlacedKind(SupportedSkill(player, skill)) is { Trap: false, Mine: false };
    }

    // Actor starts a ground attack with MoveTo (0x141e95400 -> 0x141e81c20), using the action's range and precision
    // and tolerance -1 for a point. Only flag 1 forces a swing in place. Its fixed aim shares the
    // monster walk-up's frame stepping and cancellation; the swing hold, cost, and attack timer start when the walk-up
    // reaches its goal (immediately if already in reach), with no second 0x1ab.
    public static async Task StartLockstepGroundAttack(Player player, (int X, int Y) aim, ushort skill, ushort sequence, ushort flags)
    {
        if (InTown(player)) return;
        double now = ProjectileWorldTime(player);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || PlayerActionBlocked(player, now, now)) return;
        var gem = skill == SkillCatalog.FirstSkillId ? default : GemSkillEffects(player).FirstOrDefault(g => g.Id == skill);
        int action = 0;
        CooldownUseTicket? approachTicket = null;
        if (gem.Name is not null)
        {
            if (GemSkillInstanceDisabled(player, gem.Effect, skill) is not null) return;
            if (!ProjectilePathAvailable(player, skill, gem.Effect)) return;
            if (!AttackReady(player, skill, gem.Effect, gem.Level, out _, sequence)) return;
            if (!TryBeginSkillCooldownUse(player, skill, gem.Effect, CooldownForSkill(player, skill), false, () =>
            {
                now = ProjectileWorldTime(player);
                CancelMeleeRepeats(player, now);
                action = BumpPlayerAction(player);
                SetChannelSkill(player, 0, now);
            }, out approachTicket, reserve: false, requestedAt: now)) return;
        }
        else
        {
            CancelMeleeRepeats(player, now);
            action = BumpPlayerAction(player);
            SetChannelSkill(player, 0, now);
        }
        var hand = AttackHandFor(player, skill, sequence);
        var weapon = HandWeapon(player, hand);
        string? ordinaryProjectile = gem.Name is null ? OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true)) : null;
        int epoch = player.ProjectileEpoch;
        var projectile = gem.Name is null ? null : ProjectileApproach(player, skill, gem.Effect, weapon, sequence);
        var skillStats = gem.Name is null ? null : SupportedSkill(player, skill).Stats;
        // A slam or sweep at a point walks up to its class's reach, as the predictive path does (Messages.cs).
        int range = ordinaryProjectile is not null ? OrdinaryRangedApproachRange(player, weapon)
            : projectile?.Range ?? (skillStats is null ? null : ClassAttackReach(player, gem.Effect, skillStats, hand, targeted: false))
                ?? HandMeleeSkillReach(player, gem.Name is null ? -1 : gem.Effect, hand, sequence, skillStats, weapon);
        int precision = projectile?.Precision ?? (ordinaryProjectile is null ? 1 : RangedPrecision);
        int tolerance = projectile.HasValue ? ProjectileGroundTolerance(player, gem.Effect, aim) : -1;
        LockstepAttack attack;
        player.LockstepAttack?.Fails();
        player.LockstepAttack = attack = new(action, 0, null, Math.Max(range, 1) - 1, tolerance, precision,
            () => LockstepAttackCutIn(player, skill, sequence))
        {
            GroundTarget = aim,
            GroundAttackSeconds = gem.Name is null ? () => LockstepAttackSeconds(player, skill, sequence) : null,
            AttackSeconds = () => LockstepAttackSeconds(player, skill, sequence),
        };
        try
        {
            await EndGracePeriod(player, action: true);
            await SendWorldRecord(player, player.Id, [], $"0x01ab lockstep ground {(gem.Name ?? "attack")} 0x{skill:x4} at ({aim.X}, {aim.Y}), reach {attack.Reach}", atGate: () =>
            {
                using (ProjectileMutation(player, phase: "send"))
                {
                    // A use whose cost can no longer be paid sends nothing (no walk-up, no 0x1ab): the frame pass
                    // checked it before starting the skill, but the send waits for the wire's turn, so check again here.
                    if (player.LockstepAttack != attack || !PlayerActionCurrent(player, attack.Action)
                        || !LockstepSkillCanStart(player, skill))
                    {
                        attack.Fails();
                        return null;
                    }
                    double at = player.Connection.LockstepFrame?.Start ?? ProjectileWorldTime(player);
                    StepWalkers(player, at);
                    var placed = PlaceLockstepAttack(player, attack, at);
                    return InstanceProtocol.ActionStarted(player.Id, placed.Here.X, placed.Here.Y, aim.X, aim.Y,
                        skill, sequence, flags);
                }
            }, still: () => PlayerActionCurrent(player, action));
            if (!attack.Open) attack.Fails();
            var swung = await attack.Decided;
            if (swung is not { } decided) return;
            if (player.Closed || player.LeavingArea || !PlayerActionCurrent(player, action)
                || approachTicket?.Current(player) == false) return;
            if (gem.Name is null)
            {
                if (ordinaryProjectile is not null && OrdinaryRangedReleaseCurrent(player, action, epoch)
                    && OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true)) == ordinaryProjectile)
                {
                    SetChannelSkill(player, skill, decided.Start);
                    player.ChannelSkillSequence = sequence;
                    using var celestialAttack = BeginCelestialAttack(player, SkillCatalog.FirstSkillId);
                    var distiller = await ConsumeMasterDistillerAsync(player, channelled: false,
                        still: () => OrdinaryRangedReleaseCurrent(player, action, epoch), attack: true);
                    await LaunchOrdinaryRanged(player, aim, LockstepAttackSeconds(player, skill, sequence), action,
                        epoch, ordinaryProjectile, sequence, CaptureSkillCriticalRoll(player, skill), decided.Start, distiller);
                }
                else if (skill == SkillCatalog.FirstSkillId && ordinaryProjectile is null)
                {
                    if (weapon.Melee) ConsumeAmbush(player, weapon, null);
                    TriggerStormCascade(player, aim);
                }
                return;
            }
            if (!TryBeginSkillCooldownUse(player, skill, gem.Effect, CooldownForSkill(player, skill), false,
                () => { }, out var cooldownUse, actionToken: action))
            {
                if (player.LockstepBusyUntil > decided.Start) player.LockstepBusyUntil = decided.Start;
                return;
            }
            LockstepAttackOver(player, action);
            double? swingAt = decided.Start;
            bool projectileRuntime = UsesProjectileRuntime(gem.Effect);
            Task<bool>? attackTask = projectileRuntime ? CastGemSkill(player, skill, decided.From, aim,
                sequence: sequence, actionToken: action, cooldownUse: cooldownUse, swingAt: swingAt) : null;
            if (attackTask is { IsCompletedSuccessfully: true, Result: false }) return;
            bool acknowledged = SkillAcknowledgementAllowed(player, gem.Effect, skill,
                () => cooldownUse?.CommitNativeUse(player, skill) ?? PlayerActionCurrent(player, action));
            if (acknowledged) await SendNativeCooldownRefresh(player);
            if (!projectileRuntime && acknowledged) _ = CastGemSkill(player, skill, decided.From, aim,
                sequence: sequence, actionToken: action, cooldownUse: cooldownUse, swingAt: swingAt);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        finally { LockstepAttackOver(player, attack.Action); }
    }

    // A spell walked up to its range (LockstepSpellWalksUp): its 0x1ab goes out now and the client's own action walks,
    // placed and stepped as an attack's walk-up is (PlaceLockstepAttack, StepFrames); when the client's goal test is
    // met the spell holds from that frame (HoldLockstepSpell) and is cast from where the walk stopped, as the ground
    // handler casts a use in place, with no second 0x1ab.
    public static async Task StartGroundSpellWalkUp(Player player, (int X, int Y) aim, ushort skill, ushort sequence,
        ushort flags, LockstepWalkUp up, double requestedAt = 0)
    {
        int reach = up.Reach;
        if (InTown(player)) return;
        double now = ProjectileWorldTime(player);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || PlayerActionBlocked(player, now, now)) return;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skill);
        if (gem.Name is null || GemSkillInstanceDisabled(player, gem.Effect, skill) is not null) return;
        if (up.Charge) AdvanceShieldChargeForUse(player, now, attack: true);
        CancelMeleeRepeats(player, now);
        int action = BumpPlayerAction(player);
        SetChannelSkill(player, 0, now);
        LockstepAttack attack;
        player.LockstepAttack?.Fails();
        player.LockstepAttack = attack = new(action, 0, null, reach, up.Tolerance, up.Precision, () => 0)
        {
            GroundTarget = aim,
            WalkGrid = up.WalkGrid,
            // A charge holds the player while it travels (ShieldChargeTraveling), from its use below.
            OnSwing = up.Charge
                ? start => player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, start + TickSeconds)
                : start => HoldLockstepSpell(player, skill, gem.Effect, sequence, start,
                    LockstepActionHold(player, skill, sequence, startingInFrame: true)),
        };
        try
        {
            await EndGracePeriod(player, action: true);
            bool predicted = up.Charge && PredictsMovementAction(player, null, sequence, shieldCharge: true);
            await SendWalkUp(player,
                $"{(predicted && !player.Connection.LockstepClient ? "0x01ac predicted" : "0x01ab")} "
                + $"ground spell {gem.Name} 0x{skill:x4} at ({aim.X}, {aim.Y}), walks up to range {reach}", () =>
                {
                    using (ProjectileMutation(player, phase: "send"))
                    {
                        if (player.LockstepAttack != attack || !PlayerActionCurrent(player, attack.Action)
                            || !LockstepSkillCanStart(player, skill))
                        {
                            attack.Fails();
                            return null;
                        }
                        double at = WalkUpStart(player, requestedAt);
                        StepWalkers(player, at);
                        var placed = PlaceLockstepAttack(player, attack, at);
                        return InstanceProtocol.ActionStarted(player.Id, placed.Here.X, placed.Here.Y, aim.X, aim.Y,
                            skill, sequence, flags);
                    }
                }, predictedCharge: predicted);
            if (!await WalkUpSucceeded(player, attack)) return;
            if (player.Closed || player.LeavingArea || !PlayerActionCurrent(player, action)) return;
            // The cast as the ground handler runs a use in place (flag 0x0001), from the cell the walk-up stopped at.
            byte[] use = new LoginWriter().U16(InstanceProtocol.UseSkillAtLocationId).U32((uint)aim.X).U32((uint)aim.Y)
                .U16(skill).U16(sequence).U16((ushort)(flags | 1)).ToArray();
            await OnClientMessages([(InstanceProtocol.UseSkillAtLocationId, use)], [], player, walkedUp: true);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        finally { LockstepAttackOver(player, attack.Action); }
    }

    // A Shield Charge on a monster walks up as at a point (LockstepSpellWalksUp), its tolerance the monster's size
    // (+0x180 0x1419429e0 reads the target's Positioned +0x1e3; live 2026-12-08: 2 for a Shore Crab, which the client
    // walked 15 cells around a corner to before it charged, while the server charged from where the player stood).
    static LockstepWalkUp? ChargeApproach(Player player, ushort skill, (int X, int Y) aim, double at,
        SpawnedMonster? monster = null)
    {
        int distance = Math.Max(ShieldChargeMaxDistance(player, skill), 1) - 1, size = LivingCollision.PlayerSize + 1;
        int tolerance = monster is not null ? LivingCollision.Size(monster)
            : player.Layout.Ground is { } ground && ground(aim.X, aim.Y) >= 1 ? 1 : -1;
        return GameServer.Core.World.ClientPathfinder.InReach(player.Walk.Position(at), aim, 0, distance,
            tolerance, player.Layout.Ground, size) ? null : new(distance, size, tolerance, WalkGrid: true, Charge: true);
    }

    // The walk-up of ChargeApproach: its 0x1ab (at the monster) goes out now and the client's action walks; where
    // its goal test passes, the charge runs as a use in place from there, without a second 0x1ab.
    public static async Task StartChargeAtMonster(Player player, InstanceTransfer.UseSkillOnObject use,
        SpawnedMonster m, LockstepWalkUp up, double requestedAt)
    {
        if (InTown(player)) return;
        double now = ProjectileWorldTime(player);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || PlayerActionBlocked(player, now, now)) return;
        AdvanceShieldChargeForUse(player, now, attack: true);
        CancelMeleeRepeats(player, now);
        int action = BumpPlayerAction(player);
        SetChannelSkill(player, 0, now);
        LockstepAttack attack;
        player.LockstepAttack?.Fails();
        player.LockstepAttack = attack = new(action, use.TargetId, m, up.Reach, up.Tolerance, up.Precision, () => 0)
        {
            WalkGrid = true,
            OnSwing = start => player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, start + TickSeconds),
        };
        try
        {
            await EndGracePeriod(player, action: true);
            bool predicted = PredictsMovementAction(player, null, use.Sequence, shieldCharge: true);
            await SendWalkUp(player,
                $"{(predicted && !player.Connection.LockstepClient ? "0x01ac predicted" : "0x01ab")} "
                + $"Shield Charge 0x{use.SkillId:x4} on 0x{use.TargetId:x}, "
                + $"walks up to range {up.Reach} + {up.Tolerance}",
                () =>
                {
                    using (ProjectileMutation(player, phase: "send")) return LockstepAttackAtGate(player, attack, use, requestedAt);
                }, predictedCharge: predicted);
            if (!await WalkUpSucceeded(player, attack)) return;
            if (player.Closed || player.LeavingArea || !PlayerActionCurrent(player, action) || m.Dead) return;
            await CastOn(player, use with { Flags = (ushort)(use.Flags | 1) }, m,
                player.Connection.LockstepClient ? requestedAt : ProjectileWorldTime(player), walkedUp: true);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        finally { LockstepAttackOver(player, attack.Action); }
    }

    // A predicted action needs one acknowledgement even if the path ends short. Publish it
    // with the start so a rejected or superseded start cannot end a different action.
    static Task SendWalkUp(Player player, string log, Func<byte[]?> start, bool predictedCharge = false)
    {
        if (predictedCharge && !player.Connection.LockstepClient)
            return Send(player, [], log, atGate: () =>
            {
                if (start() is not { } record) return null;
                return LeapSlamAcknowledgement(player, [.. record, .. InstanceProtocol.ActionEnded(player.Id)]);
            });
        return SendWorldRecords(player, player.Id, () =>
        {
            if (start() is not { } record) return null;
            return player.Connection.LockstepClient ? [record] : [record, InstanceProtocol.ActionEnded(player.Id)];
        }, log);
    }

    // Lockstep decides during StepWalkUp. Predictive advances the ordinary walk on the area clock.
    // Recheck the actual cell and target before releasing, including after a block or a replacement order.
    static async Task<bool> WalkUpSucceeded(Player player, LockstepAttack attack)
    {
        if (!attack.Open) attack.Fails();
        if (player.Connection.LockstepClient) return await attack.Decided is not null;
        int epoch = player.ProjectileEpoch, interruption = player.ActionInterruptionGeneration;
        while (attack.Open)
        {
            // Resume next frame. TickSeconds (33.33 ms) rounds up to two 33 ms frames, which
            // publishes the charge speed late enough to stop a predicted charge mid-travel.
            // Outside running frames a zero delay completes synchronously.
            await AreaDelay(player, player.Frames.Running ? 0 : TickSeconds);
            using (ProjectileMutation(player))
            {
                if (!CurrentGameWork || !player.ProjectileActive(epoch) || player.Connection.LockstepClient
                    || player.ActionInterruptionGeneration != interruption
                    || player.LockstepAttack != attack || !PlayerActionCurrent(player, attack.Action)
                    || attack.Target is { } target && (target.Dead || player.Area.Monsters.GetValueOrDefault(attack.TargetId) != target))
                    return false;
                double at = ProjectileWorldTime(player);
                StepWalkers(player, at);
                var here = player.Walk.Position(at);
                var aim = attack.AimAt(at);
                if (player.Walk.InReachOf(here, aim, attack.Reach, attack.Tolerance))
                {
                    player.Walk.Cancel(at);
                    attack.Swings(at, at, here);
                }
                // Reached describes the planned path. It can be true while we are still walking.
                else if (player.Walk.ArrivesAt <= at && player.Walk.Reached)
                {
                    if (attack.Target is null || player.Walk.SearchedFor == aim) return false;
                    player.Walk.Approach(aim.X, aim.Y, attack.Reach, at, attack.Tolerance, attack.Precision, attack.WalkGrid);
                    if (player.Walk.Reached && !player.Walk.ReachedGoal) return false;
                }
            }
        }
        return await attack.Decided is not null;
    }

    // A spell or attack advances in its first native frame and carries leftover dt across 33 ms ticks when the next
    // 0x01ab is pre-queued in Actor +0x1c0 (0x141dbf670). Preserve the continuous start time inside [frameStart, frameEnd]
    // so both attacks and spells match Predictive APS/CPS up to the client's 1-start-per-frame (+0x29c) ceiling.
    public static void HoldLockstepSkill(Player player, ushort sequence, double frameStart, double at) =>
        HoldLockstepSkill(player, sequence, frameStart, at, player.LockstepSkill.Aim, player.LockstepSkill.Flags,
            LockstepSkillCannotPreQueue(player, player.LockstepSkill.Skill));

    static void HoldLockstepSkill(Player player, ushort sequence, double frameStart, double at,
        (int X, int Y) requestAim, ushort requestFlags, bool cannotPreQueue)
    {
        bool monster = player.LockstepSkill.Target is { } target && target != player.Id;
        ushort requested = player.LockstepSkill.Skill;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == requested);
        bool thrown = gem.Name is not null && PlacedKind(SupportedSkill(player, requested)) is not { Trap: false, Mine: false };
        bool spell = gem.Name is not null && !thrown && !IsTotemSkill(player, requested) && SkillsFor(player).IsSpell(gem.Effect) && !SkillsFor(player).IsAttack(gem.Effect);
        bool isAttack = requested == SkillCatalog.FirstSkillId
            || gem.Name is not null && !thrown && !IsTotemSkill(player, requested) && SkillsFor(player).IsAttack(gem.Effect);
        double frameLen = FrameMs / 1000.0;
        double frameEnd = player.Connection.LockstepFrame?.End ?? (frameStart + frameLen);
        bool earlyCancel = player.LockstepCastWindow is { } cw && frameStart < cw.Start + cw.Duration
            && LockstepPlayerFree(player, frameStart);
        player.LockstepCastWindow = null;
        double prevEnd = earlyCancel || cannotPreQueue ? frameStart
            : Math.Max(player.LockstepActionBackswingUntil, Math.Max(player.NextAttackAt, player.LockstepBusyUntil));
        if (!cannotPreQueue)
            prevEnd = Math.Max(prevEnd, LockstepLeapRepeatAt(player, gem.Name is null ? null : gem.Effect, frameStart));
        double actualStart = prevEnd > frameStart && prevEnd <= frameEnd ? prevEnd : frameStart;
        player.LockstepActionStartedAt = actualStart;
        player.LockstepActionScheduledAt = actualStart;
        // Only skills that go through LockstepAttackStart or StartLockstepGroundAttack defer their hold until the
        // walk-up reaches its swing; immediate casts on a monster (spells, totems, traps/mines, movement skills, and
        // attack gems with "always attack without moving", Flags bit 0) hold from here.
        bool defersHold = monster
            ? requested == SkillCatalog.FirstSkillId
                || gem.Name is not null && !thrown && !IsTotemSkill(player, requested)
                    && SkillsFor(player).IsAttack(gem.Effect) && AttackUsesWalkUp(player, gem.Effect)
                    && (requestFlags & 0x1) == 0
            : LockstepGroundAttack(player, requested, requestFlags)
                || LockstepSpellWalksUp(player, requested, requestFlags, requestAim, frameStart) is not null;
        if (defersHold)
        {
            player.LockstepTotemHoldUntil = 0;
            return;
        }
        double hold = LockstepActionHold(player, requested, sequence,
            startingInFrame: player.Connection.LockstepFrame.HasValue, requestAim: requestAim, requestFlags: requestFlags);
        if (spell) HoldLockstepSpell(player, requested, gem.Effect, sequence, actualStart, hold);
        else if (hold <= 0)
        {
            player.LockstepTotemHoldUntil = 0;
            player.LockstepBusyUntil = actualStart;
        }
        else if (isAttack)
        {
            // LockstepAttackCutIn already reads the clip's lock_cancelling keyframe (or contact) from client.db;
            // hold directly to it (clamped to duration) without an extra +frameLen frame that makes Move-cancels sluggish.
            player.LockstepTotemHoldUntil = 0;
            string? effectId = gem.Name is null ? null : SkillsFor(player).EffectId(gem.Effect);
            if (effectId is VaalCycloneEffect or VaalFlickerStrikeEffect)
            {
                double duration = LockstepAttackSeconds(player, requested, sequence);
                player.LockstepBusyUntil = actualStart + duration;
            }
            else
            {
                double duration = LockstepAttackSeconds(player, requested, sequence);
                player.LockstepBusyUntil = Math.Min(actualStart + duration, actualStart + hold);
            }
        }
        else
        {
            // A totem placement's hold: only a totem skill's hold lets the client's own Move through. Any other
            // skill reaching this branch leaves the flag off.
            player.LockstepBusyUntil = actualStart + hold;
            player.LockstepTotemHoldUntil = IsTotemSkill(player, requested) ? player.LockstepBusyUntil : 0;
        }
    }

    // Whether the requested skill can actually start right now (enabled and payable). Checked before HoldLockstepSkill
    // so an unpayable cast (e.g. insufficient mana) does not advance LockstepBusyUntil and block subsequent Moves.
    static bool LockstepSkillCanStart(Player player, ushort skillId) => LockstepSkillCanStart(player, skillId, out _);

    static bool LockstepSkillCanStart(Player player, ushort skillId, out int? effect, bool paid = false)
    {
        effect = null;
        if (skillId == 0) return false;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
        if (gem.Name is null) return true;
        effect = gem.Effect;
        if (GemSkillInstanceDisabled(player, gem.Effect, skillId) is { } disabled)
        {
            if (IsDashMovementEffect(SkillsFor(player).EffectId(gem.Effect)))
                RefuseDash(player, skillId, player.LockstepSkill.Aim, disabled);
            return false;
        }
        if (SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is not null) return true;
        if (!paid && PaysOnUse(player, skillId, gem.Effect) && !CanPaySkillCost(player, skillId))
        {
            if (IsDashMovementEffect(SkillsFor(player).EffectId(gem.Effect)))
                RefuseDash(player, skillId, player.LockstepSkill.Aim, "cost");
            return false;
        }
        return true;
    }

    // How long a use started at the ground or on the player holds it: an attack until the client lets a Move cut in
    // (LockstepAttackCutIn), a spell repeat for its adjusted cast time, a channel not at all (it
    // runs until the release).
    public static double LockstepActionHold(Player player, ushort skill, ushort sequence) =>
        LockstepActionHold(player, skill, sequence, startingInFrame: false);

    static double LockstepActionHold(Player player, ushort skill, ushort sequence, bool startingInFrame,
        (int X, int Y)? requestAim = null, ushort? requestFlags = null)
    {
        if (GemSkillEffects(player).FirstOrDefault(g => g.Id == skill) is { Name: not null } gem)
        {
            var supported = SupportedSkill(player, skill);
            var placed = PlacedKind(supported);
            if (placed.Trap || placed.Mine)
            {
                var stats = CharacterPlayerStats(player);
                int mineCount = placed.Mine ? PlacedSkillCount(player, supported, mine: true) : 0;
                if (mineCount > 1)
                    mineCount = ReservableMineCount(player, skill, supported, mineCount, PlacedSkillLimit(player, supported, mine: true));
                return PlacedThrowActionSeconds(player, supported.Effect,
                    n => GolemStat(supported.Stats, n) + GolemStat(stats, n), placed.Mine, mineCount);
            }
            if (IsTotemSkill(player, skill))
                return Math.Max(TickSeconds, TotemPlacementSeconds(player, skill, gem.Effect));
            string? effectId = SkillsFor(player).EffectId(gem.Effect);
            if (effectId == VaalCycloneEffect)
            {
                double duration = SkillDurationModifiers.Seconds(supported.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    n => CharacterPlayerStats(player).GetValueOrDefault(n), n => supported.Stats.GetValueOrDefault(n),
                    SkillDurationModifiers.Kinds.Vaal);
                return Math.Max(TickSeconds, duration);
            }
            if (effectId == VaalFlickerStrikeEffect)
                return VaalFlickerDuration(player, skill, sequence);
            if (IsWhirlingBlades(effectId))
            {
                // 3.29 Whirling Blades flurry (0x141b5d9a0): attackSeconds * length / 55 * (433 / 1100) to hit_ground,
                // measured over the same clamped/obstacle-resolved landing the travel action uses.
                double attack = SupportedAttackSeconds(player, skill, sequence);
                if (requestAim is null && !player.LockstepSkill.Active) return Math.Max(TickSeconds, attack);
                double frameAt = player.Connection.LockstepClient && player.Connection.LockstepFrame is { } wbFrame
                    ? wbFrame.Start : AreaTime(player);
                var start = player.Walk.Position(frameAt);
                var aim = requestAim ?? player.LockstepSkill.Aim;
                ushort flags = requestFlags ?? player.LockstepSkill.Flags;
                var landing = MovementLanding(player, gem.Effect, start, aim, skill, flags);
                double length = Dist(start, landing);
                return Math.Max(TickSeconds, attack * length / 55 * (433d / 1100));
            }
            if (SkillsFor(player).IsChannelled(gem.Effect)) return 0;
            if (IsDashEffect(SkillsFor(player).EffectId(gem.Effect)))
                return SkillsFor(player).CastTimeMs(gem.Effect) / 1000d / PlayerActionFactor(player)
                    * (1d + DashRepeatCount(player, skill, gem.Effect, supported.Stats, CharacterPlayerStats(player)));
            // The native spell duration divides the virtual base by cast speed (0x1419f1960).
            // The repeat counter restarts the same action (0x1419e6370); hold through every cast, not just its first.
            // Reuse the cast path's skill-specific speed and action speed; a refused cast holds no action.
            if (SkillsFor(player).IsSpell(gem.Effect) && !SkillsFor(player).IsAttack(gem.Effect))
                return (SpellTimingFor(player, gem.Effect, skill)?.DurationSeconds ?? 0)
                    * (1d + SpellRepeats(player, skill, gem.Effect)) / PlayerActionFactor(player);
            if (!SkillsFor(player).IsAttack(gem.Effect))
            {
                if (SkillsFor(player).IsWarcry(gem.Effect))
                    // UseWarcry sets the release frame after payment, which can change action speed.
                    return startingInFrame ? TickSeconds
                        : WarcryCastSeconds(player, gem.Effect, CharacterPlayerStats(player), supported.Stats);
                return SkillsFor(player).CastTimeMs(gem.Effect) / 1000d / PlayerActionFactor(player);
            }
            // LeapSlam::CanCancel (0x1412faf60) clears +0x368 at hit_ground and allows cancellation at contact = hit_ground
            // (0x141942cf0). With startup skip (0x1419fda80, seek to leave_ground - 10 ms), the client lands at timing.Land
            // (~36% of attack time), not the unskipped clip fraction (~67-74%) which locked the player after landing.
            if (IsLeapSlam(player, gem.Effect))
            {
                try
                {
                    return LeapSlamTiming(player, skill, gem.Effect, SupportedAttackSeconds(player, skill, sequence),
                        MovementSkillDelayed(player, AreaTime(player), sequence, player.ActionCount + 1)).Land;
                }
                catch (InvalidOperationException) { }
            }
            // ShieldCharge::CanCancel (0x141a6fd50) blocks cancellation while traveling (+0x3e5 != 0), which LockstepPlayerFree
            // enforces dynamically via ShieldChargeTraveling (automatically shortening on body/wall stops); once arrived,
            // charge_*_end has contact = 0. No-charge uses (< 24 cells) set their own in-place bash hold in BeginShieldCharge.
            // Keep a 1-frame guard until BeginShieldCharge runs so a spilled frame cannot let a held Move clobber the charge.
            if (ShieldChargeBonusPct(player, skill, gem.Effect) != 0) return TickSeconds;
        }
        return LockstepAttackCutIn(player, skill, sequence);
    }

    // Flame Dash skips its wind-up (FlameDash's start, 0x141d397d6): with enable_movement_skill_animation_skipping, which
    // every character has (Metadata/Characters/Character.ot), and no spell repeat to come, its clip starts at the
    // contact, so the client's action is the clip's rest and a Move cuts it at the lock_cancelling (Leap Slam's skip is
    // LeapSlamTiming). A use while instant_movement_skill_delay from another use runs plays the whole clip
    // (0x141944d40, MovementSkillDelay.cs). Null when it plays the whole clip.
    static (double Hold, GameServer.Core.World.LockstepCastWindow Window)? LockstepSkippedCast(Player player, ushort skill,
        int effect, ushort sequence, double start, double duration)
    {
        var skills = SkillsFor(player);
        if (duration <= 0 || SkillCatalog.ActionTypeId(effect) != "FlameDash" || SpellRepeats(player, skill, effect) > 0
            || MovementSkillDelayed(player, start, sequence, player.ActionCount + 1)) return null;
        string ao = PlayerAnimatedObject(player);
        return Animations.SkippedCastWindow(ao, AnimationWeaponProfileFor(player), CastAnimationKind.Projectile, start, duration);
    }

    static GameServer.Core.World.LockstepCastWindow? LockstepSpellMoveWindow(Player player, ushort skill, int effect, double start, double duration)
    {
        // Ordinary non-channelled spells share the clip gate (0x141942b50). Ordinary repeats allow its early window
        // only on the first cast and its late window only on the final cast (0x1419e6460).
        var skills = SkillsFor(player);
        if (duration <= 0 || !skills.IsSpell(effect) || skills.IsAttack(effect) || skills.IsChannelled(effect)
            || skills.IsInstant(effect) || skills.IsMovement(effect) || IsTotemSkill(player, skill)
            || PlacedKind(SupportedSkill(player, skill)) is not { Trap: false, Mine: false }) return null;
        int repeats = SpellRepeats(player, skill, effect);
        var own = SupportedStats(player, skill);
        bool Has(uint name) => name is var key && own.GetValueOrDefault(key) != 0;
        // These overrides bypass the repeat-stage gate; retain the full hold until their separate windows are modeled.
        if (repeats > 0 && (Has(Stat.MultistrikeDamagePlusPctFinalOnFirstRepeat)
            || Has(Stat.MultistrikeDamagePlusPctFinalOnSecondRepeat))) return null;
        bool cannotCancelBeforeContact = Has(Stat.CannotCancelSkillBeforeContactPoint);
        var kind = !skills.IsProjectile(effect) && (skills.IsArea(effect) || skills.HasType(effect, "AreaSpell"))
            ? CastAnimationKind.Area : CastAnimationKind.Projectile;
        string ao = PlayerAnimatedObject(player);
        var weapon = AnimationWeaponProfileFor(player);
        // The spell's own clip where the class ACT gives one (Firestorm's spell_aoe_maul frees at its lock_cancelling,
        // 766 of 1133 ms), else the projectile or area cast clip.
        var window = LockstepActionClip(player, skills, ao, weapon, effect, 0, duration)?.SpellMoveWindow(start, duration / (1d + repeats), cannotCancelBeforeContact)
            ?? Animations.SpellMoveWindow(ao, weapon, kind,
            start, duration / (1d + repeats), cannotCancelBeforeContact);
        return window is { } cast ? cast with
        {
            Duration = duration,
            LateFrom = duration - cast.Duration + cast.LateFrom,
            ActionHash = skills.ActionHash(effect),
        } : null;
    }

    // The attack time of a held attack skill, as its handler paces it (Attack, CastGemSkill).
    // A dual-wielded use takes its own hand's time (AttackHands, from the use's sequence).
    static double LockstepAttackSeconds(Player player, ushort skill, ushort sequence = 0) => skill == SkillCatalog.FirstSkillId
        ? Math.Max(TickSeconds, DefaultAttackSeconds(player, sequence, CharacterPlayerStats(player)) / PlayerActionFactor(player))
        : ShieldWeapon(player, skill) is { } shieldWeapon
            ? SupportedOffHandAttackSeconds(player, skill, shieldWeapon)
            : StartingAttackSeconds(player, skill, sequence);

    // When, after a swing's start, the client lets a Move cut the attack short: its clip's lock_cancelling keyframe where
    // it has one, else its contact (live 2026-11-03, the first Move the client ran at once: a wand's 0.334 s into a
    // 0.667 s attack at a 0.300 s contact, a one-hand sword's 0.58 s into a 0.645 s attack at a 0.56 s contact, a bow's
    // 0.40 s into 0.714 s at its lock_cancelling, 600 of 1066 ms, with the contact at 0.27). A Move sent before that is
    // queued on the client until then (0x141e937b0 takes it, the actor runs it at the keyframe), while the server's
    // estimate would walk alone. The default attack's keyframes are its stance clip's (DefaultAttackClip.CutInSeconds);
    // an attack gem's cut-in uses its clip's lock_cancelling keyframe (or contact when none is listed, AttackCutIn).
    public static double LockstepAttackCutIn(Player player, ushort skill, ushort sequence = 0)
    {
        double seconds = LockstepAttackSeconds(player, skill, sequence);
        var skills = SkillsFor(player);
        string ao = PlayerAnimatedObject(player);
        var weapon = AnimationWeaponProfileFor(player);
        if (skill == SkillCatalog.FirstSkillId)
            return Animations.DefaultAttackCutInSeconds(ao, weapon, sequence, seconds);
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skill);
        // Bladestorm's swing is not cut short at its clip's lock_cancelling keyframe: a lockstep client stood through the
        // whole attack and ignored the walk orders sent at the keyframe (live 2026-11-30, trace-sync.js against
        // Game_TRACE=sync, 20 of 20 casts: the server walked 0.82 s into a ~0.98 s attack, the client only after it, and
        // snapped 10-20 cells forward to the server's cell ~1.1 s after the cast). Hold for the full attack time.
        if (gem.Name is not null && IsBladestorm(skills.EffectId(gem.Effect))) return seconds;
        // The clip the class plays for the skill's action, with its Melee damage windows (ActionClip.AttackCutInSeconds),
        // where the data gives one; else a clip named after the skill.
        if (gem.Name is not null && skills.ActionHash(gem.Effect) != HolyHammersAction
            && LockstepActionClip(player, skills, ao, weapon, gem.Effect, sequence, seconds) is { } actionClip)
            return actionClip.AttackCutInSeconds(seconds);
        string? clip = gem.Name is not null && skills.EffectId(gem.Effect) is { } effectId
            ? skills.ActionHash(gem.Effect) == HolyHammersAction ? HolyHammersSourceClip(weapon)
                : SkillClipName(TransfiguredBase(effectId) ?? effectId)
            : null;
        return seconds * Animations.AttackCutIn(ao, weapon, clip);
    }

    // The clip the client plays for a gem's action (AnimationContacts.ActionClip): SkillAnimations.Key's row in the
    // weapon's stance, at the use's step of the ACT pool. A `then` pool is a combo the client plays in turn (a mace's
    // Glacial Hammer: attack_maul_01a, attack_maul_01b, bash1_mace). The actor keeps the combo's next step per row
    // (0x141e9e8d0, 0x141e952d0 moves it on when the action ends); when another animation starts (idle, a walk, another
    // skill) it keeps it aside for one second of frame time (0x141e9ee20 sets the countdown to 1.0, the actor's tick
    // 0x141e957f0 runs it down) and a use of the same row in that second goes on with it, a later one starts over. It
    // keeps only one: another combo row or a stance change (0x141e9d3f0) starts the earlier one over, an action without
    // a combo leaves it. The action's end is taken at its full length; a walk that cuts it short starts the client's
    // second earlier. A use asked again with its sequence keeps its step; sequence 0 (a use without one) reads the step
    // without moving it. Null without data for the skill, the class or the stance.
    const double ClipComboKeepSeconds = 1.0;
    sealed class ClipCombo { public string Stance = ""; public string Row = ""; public ushort Sequence; public int Step; public double StartAt, EndAt; }
    static readonly Store<Player, ClipCombo> ClipCombos = new();

    static ActionClip? LockstepActionClip(Player player, SkillCatalog skills, string ao, WeaponProfile weapon,
        int effect, ushort sequence, double seconds)
    {
        if (SkillAnimations.Key(skills, effect, weapon.DualWield) is not { } row) return null;
        int count = Animations.ActionClipCount(ao, weapon, row);
        if (count == 0) return null;
        string stance = weapon.Stance ?? "";
        int step = 0;
        if (count > 1)
        {
            var combo = ClipCombos.GetValue(player, static _ => new());
            bool same = combo.Stance == stance && combo.Row == row;
            if (same && (sequence == 0 || combo.Sequence == sequence)) step = combo.Step;
            else if (sequence != 0)
            {
                // A new area's clock starts again: a combo from before it starts over.
                double now = AreaTime(player);
                bool goesOn = same && now >= combo.StartAt && now - combo.EndAt <= ClipComboKeepSeconds;
                step = goesOn ? (combo.Step + 1) % count : 0;
                (combo.Stance, combo.Row, combo.Sequence, combo.Step, combo.StartAt, combo.EndAt) = (stance, row, sequence, step, now, now + seconds);
            }
        }
        else if (sequence != 0 && ClipCombos.TryGetValue(player, out var existing) && existing.Stance != stance)
        {
            ClipCombos.Remove(player);
        }
        return Animations.ActionClip(ao, weapon, row, step);
    }

    // The walk-up is over: the swing began in the frame [start, end] (the order's own, or the step pass's goal frame), from
    // where the stop leaves the player. It holds him for the attack's Hold (until the client lets a Move cut in,
    // LockstepAttackCutIn) from that frame's end (live: a wand's first Move 0.333 s after the client's start was refused
    // at a 0.3335 s contact, 0.334 s taken), set here so a held Move in the same frame pass waits for it. Its attack time
    // is the one the swing starts with, as the actor's animation takes it then (0x141e9c700, a monster's +0x26c), so a
    // chill or a buff gone during the walk-up counts. Not traced for a walk-up's swing: no timer of the player's own
    // swing was found (Actor +0x26c stays 0), so it is dated as a monster's walk-up swing is (its +0x26c one frame down
    // at its frame's end, 48 of 48). Under conn.Monsters.
    public static void LockstepAttackSwings(Player player, LockstepAttack attack, double start, double end)
    {
        double swingStart = player.LockstepActionScheduledAt >= start && player.LockstepActionScheduledAt <= end
            ? player.LockstepActionScheduledAt : start;
        player.LockstepActionStartedAt = swingStart;
        double hold = attack.Hold();
        if (attack.GroundAttackSeconds is { } seconds)
        {
            double duration = seconds();
            player.NextAttackAt = AttackTiming.After(swingStart, player.NextAttackAt, duration);
            player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, Math.Min(swingStart + duration, swingStart + hold));
        }
        else if (attack.AttackSeconds is { } attackDuration)
        {
            double duration = attackDuration();
            player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, Math.Min(swingStart + duration, swingStart + hold));
        }
        else
            player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, swingStart + hold);
        attack.OnSwing?.Invoke(swingStart);
        attack.Swings(swingStart, end, player.Walk.Destination);
    }

    // The attack is over, swung or not: nothing more holds the held skill's next use.
    public static void LockstepAttackOver(Player player, int action)
    {
        if (player.LockstepAttack is { } attack && attack.Action == action)
        {
            attack.Fails();
            player.LockstepAttack = null;
        }
    }

    // C→S 0x192 on a channel: GGG answers with its new target (40 ms later). The channel's own hits run as ever.
    public static Task AimLockstepChannel(Player player)
    {
        (ushort Sequence, (int X, int Y) Aim)? channel;
        channel = player.LockstepSkill.Channel is { } sequence ? (sequence, player.LockstepSkill.Aim) : null;
        if (channel is { } current) AimChannelTriggers(player, current.Aim);
        return channel is { } c
            ? SendChannelAim(player, c.Sequence, c.Aim)
            : Task.CompletedTask;
    }

    static Task SendChannelAim(Player player, ushort sequence, (int X, int Y) aim) =>
        SendWorldRecord(player, player.Id, InstanceProtocol.ActionTarget(player.Id, sequence, aim.X, aim.Y),
            $"0x01ad channel aims at ({aim.X}, {aim.Y})");
}

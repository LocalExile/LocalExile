using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string VaalCycloneEffect = "VaalCyclone";
    static readonly RuleTable<Player, VaalCycloneRun> VaalCyclones = new();

    sealed record VaalCycloneRun(int Action, int Epoch, int Interruption, double End, (int X, int Y) Origin);

    static bool VaalCycloneHolds(Player player, double at) =>
        VaalCyclones.TryGetValue(player, out var run)
        && at < run.End && run.Epoch == player.ProjectileEpoch && player.PlayerLife > 0
        && run.Action == player.ActionCount && run.Interruption == player.ActionInterruptionGeneration
        && !player.Closed && !player.LeavingArea;

    internal static bool VaalCycloneHoldsQuiet(Player player) =>
        player.Area is not null && VaalCycloneHolds(player, AreaTime(player));

    // Ends the run at its anchored lockstep frame boundary and clears its 0x01b3 immunity stats before that frame's
    // next 0x01ab Move or skill is composed.
    internal static bool ExpireVaalCyclone(Player player, double at)
    {
        if (!VaalCyclones.TryGetValue(player, out var run) || at < run.End) return false;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (VaalCyclones.TryGetValue(player, out var current) && ReferenceEquals(run, current))
            {
                VaalCyclones.Remove(player);
                if (!player.Closed && !player.LeavingArea) PublishVaalCycloneStats(player, false);
            }
        }
        return true;
    }

    // Vaal Cyclone grants its immunity stats intrinsically (ActiveSkills rows 327/328): cannot_be_knocked_back (982),
    // base_cannot_be_stunned (704), cannot_be_stunned (1194) and cannot_be_stunned_by_spells (7488). Publish them in
    // 0x01b3 on start and clear them on end, before the next action of that frame.
    static void PublishVaalCycloneStats(Player player, bool active)
    {
        if (!player.Frames.Running || !player.Area.Stats.HasWritten(player.Id)) return;
        if (active)
        {
            player.Area.Stats.Set(player.Id, Stat.CannotBeKnockedBack, 1);
            player.Area.Stats.Set(player.Id, Stat.BaseCannotBeStunned, 1);
            player.Area.Stats.Set(player.Id, Stat.CannotBeStunned, 1);
            player.Area.Stats.Set(player.Id, Stat.CannotBeStunnedBySpells, 1);
            return;
        }
        // Restore the character's own immunities after the channel ends instead of overriding unrelated
        // flask/item/ascendancy sources with a bare zero in AreaStats' single-key layer.
        var caster = CharacterPlayerStats(player);
        player.Area.Stats.Set(player.Id, Stat.CannotBeKnockedBack, caster.GetValueOrDefault(Stat.CannotBeKnockedBack));
        player.Area.Stats.Set(player.Id, Stat.BaseCannotBeStunned, caster.GetValueOrDefault(Stat.BaseCannotBeStunned));
        player.Area.Stats.Set(player.Id, Stat.CannotBeStunned, caster.GetValueOrDefault(Stat.CannotBeStunned));
        player.Area.Stats.Set(player.Id, Stat.CannotBeStunnedBySpells, caster.GetValueOrDefault(Stat.CannotBeStunnedBySpells));
    }

    static bool StartVaalCyclone(Player player, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        int action, ushort sequence, VaalUseReservation paid, Func<bool> current)
    {
        var source = SupportedSkill(player, gem.Id);
        var caster = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(source.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            caster.GetValueOrDefault, source.Stats.GetValueOrDefault, SkillDurationModifiers.Kinds.Vaal);
        double interval = SupportedAttackSeconds(player, gem.Id, sequence);
        if (duration <= 0 || interval <= 0 || !current()) return false;
        double at = LockstepScheduledAt(player, AreaTime(player));
        var run = new VaalCycloneRun(action, player.ProjectileEpoch, player.ActionInterruptionGeneration,
            at + duration, player.Walk.Position(at));
        double overheat;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!current()) return false;
            overheat = ConsumeOverheatAilmentMore(player, source.Stats.GetValueOrDefault, at);
            player.Walk.Cancel(at);
            VaalCyclones.AddOrUpdate(player, run);
            PublishVaalCycloneStats(player, true);
        }
        _ = RunVaalCyclone(player, gem, source, run, at, interval, sequence, paid, overheat);
        return true;
    }

    static async Task RunVaalCyclone(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        VaalCycloneRun run, double start, double interval, ushort sequence, VaalUseReservation paid, double overheat)
    {
        bool Current()
        {
            double now = AreaTime(player);
            return CurrentGameWork && VaalCycloneHolds(player, now)
                && VaalCyclones.TryGetValue(player, out var published) && ReferenceEquals(run, published)
                && !PlayerActionBlocked(player, now, now)
                && SameTriggerSource(source, SupportedSkill(player, gem.Id))
                && GemSkillInstanceDisabled(player, gem.Effect, gem.Id) is null;
        }
        try
        {
            // The 3.29 cyclone timer starts at 0 (FUN_141be6d00/0x141be6f00): the first pull and hit land at t=0.
            bool first = true;
            for (double due = start; due < run.End; due += interval)
            {
                double wait = due - AreaTime(player);
                if (!first || wait > 1e-6) await AreaDelay(player, Math.Max(0, wait));
                first = false;
                await WhilePaused(player);
                if (!Current()) return;
                var areaStats = SkillAreaStats(player, source.Stats, gem.Effect);
                int pullRadius = SkillArea.Radius(100, areaStats.GetValueOrDefault, spell: false);
                int hitRadius = SkillRadius(player, source.Stats, spell: false, gem.Effect);
                using (ProjectileMutation(player))
                {
                    if (!Current()) return;
                    PullVaalCycloneTargets(player, run.Origin, pullRadius, AreaTime(player));
                }
                await AreaSkillHitForUse(ruthlessUse: RuthlessUse.None, player, gem.Id, gem, run.Origin, run.Origin,
                    immediate: true, sequence: sequence, radiusOverride: hitRadius, triggeredCurrent: Current,
                    criticalRoll: paid.CriticalRoll, hitAndAilmentMore: paid.PactDamageMore, savedVaalPayment: paid,
                    ailmentMore: overheat);
            }
            await AreaDelay(player, Math.Max(0, run.End - AreaTime(player)));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            lock (LevelUpdatesFor(player).Gate)
                if (VaalCyclones.TryGetValue(player, out var current) && ReferenceEquals(run, current))
                {
                    VaalCyclones.Remove(player);
                    if (!player.Closed && !player.LeavingArea) PublishVaalCycloneStats(player, false);
                }
        }
    }

    const double VaalCyclonePullCellsPerPulse = 4.0;
    const double VaalCyclonePullCellsPerSecond = 37.5;

    // 3.29 VaalCyclone::PullTarget (0x141be6fc0) skips cannot_be_knocked_back and uninterruptible actions and slides
    // the victim 4 cells per pulse at 37.5 cells/s (FUN_141e37390), with no 0x01b7 teleport and no knockback stun lock
    // (KnockbackDelaySeconds): the client sees a smooth 0x01ba move and the server's walker takes the same slide.
    static void PullVaalCycloneTargets(Player player, (int X, int Y) origin, int radius, double now)
    {
        if (radius <= 0) return;
        foreach (var (_, enemy) in player.Area.MonstersNear(origin, radius))
        {
            if (!KnockbackAllowed(enemy, now) || enemy.OwnerId is not null || enemy.WorldHidden
                || VaalCyclonePullUninterruptible(enemy, now)) continue;
            var position = enemy.Walk.Position(now);
            int size = Math.Max(0, LivingCollision.Size(enemy));
            if (Dist(origin, position) > radius + size || !MeleeArcSight(player, origin, position)) continue;
            if (KnockbackDestination(origin, position, VaalCyclonePullCellsPerPulse,
                    (x, y) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y)),
                    reversed: true, minSeparation: LivingCollision.PlayerSize + size) is not { } to) continue;
            double seconds = Dist(position, to) / VaalCyclonePullCellsPerSecond;
            if (seconds <= 0) continue;
            CancelVaalCyclonePullAction(player, enemy, now);
            enemy.Walk.Slide(to.X, to.Y, seconds, now);
            enemy.KnockbackPending = null;
            enemy.NativeKnockbackPending = null;
            enemy.SlidePending = (to.X, to.Y, (float)seconds, enemy.ActionGeneration);
        }
    }

    // 3.29 PullTarget refuses actions whose CanCancel is false. A wind-up that is immune to stun or knockback
    // is the server's uninterruptible action; ordinary casts/swings are interrupted by the pull.
    static bool VaalCyclonePullUninterruptible(SpawnedMonster enemy, double now) =>
        enemy.StageRunning || enemy.Scripted
        || (now < enemy.BusyUntil && now >= enemy.SwingOrderedAt
            && enemy.SwingGeneration is int generation && generation == enemy.ActionGeneration
            && (enemy.KnockbackImmuneSwing == generation || enemy.StunImmuneSwing == generation));

    static void CancelVaalCyclonePullAction(Player player, SpawnedMonster enemy, double now)
    {
        enemy.ActionGeneration++;
        if (enemy.SwingGeneration is null && enemy.QueuedActionGeneration is null && now >= enemy.BusyUntil) return;
        ReleaseInterruptedAction(enemy);
        CancelMonsterAction(player.Area, enemy);
        enemy.MeleeClock = null;
        enemy.BusyUntil = Math.Min(enemy.BusyUntil, now);
    }
}

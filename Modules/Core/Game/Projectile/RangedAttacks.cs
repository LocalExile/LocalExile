using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static async Task UseOrdinaryRangedAtGround(Player player, InstanceProtocol.UseSkillAtLocation use, double at, string projectileId)
    {
        try
        {
            var aim = (use.X, use.Y);
            int epoch = player.ProjectileEpoch;
            bool stationary = player.Connection.LockstepClient && (use.Flags & 1) != 0;
            double duration = stationary ? LockstepAttackSeconds(player, use.SkillId, use.Slot)
                : DefaultAttackSeconds(player, use.Slot, CharacterPlayerStats(player));
            int? walkAction = null;
            if (!player.Connection.LockstepClient && (use.Flags & 1) == 0)
            {
                var weapon = HandWeapon(player, DefaultAttackHand(player, use.Slot));
                int range = Math.Max(OrdinaryRangedApproachRange(player, weapon), 1) - 1;
                double arrive;
                (int X, int Y) here;
                using (ProjectileMutation(player))
                {
                    here = player.Walk.Position(at);
                    if (GroundAttackWalks(here, aim, range))
                    {
                        double now = ProjectileWorldTime(player);
                        if (!player.ProjectileActive(epoch) || player.Paused || player.RageRetired || player.PlayerLife == 0
                            || PlayerActionBlocked(player, at, now) || !AttackReadyAt(player, now, player.NextAttackAt, duration)) return;
                        walkAction = Interlocked.Increment(ref player.ActionCount);
                        SetChannelSkill(player, 0, at);
                        arrive = player.Walk.Approach(use.X, use.Y, range, at, precision: RangedPrecision).At;
                    }
                    else arrive = at;
                }
                if (walkAction is { } approach)
                {
                    await SendWorldRecord(player, player.Id,
                        InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, use.X, use.Y, use.SkillId, use.Slot, use.Flags),
                        $"0x01ab ranged attack-move to ({use.X}, {use.Y}) from ({here.X}, {here.Y})",
                        still: () => OrdinaryRangedReleaseCurrent(player, approach, epoch));
                    if (!OrdinaryRangedReleaseCurrent(player, approach, epoch)) return;
                    double remaining = arrive - AreaTime(player);
                    if (remaining > 0) await AreaDelay(player, remaining);
                    if (!OrdinaryRangedReleaseCurrent(player, approach, epoch)
                        || !await WaitProjectileTime(player, arrive, epoch)) return;
                    at = AreaTime(player);
                    if (!player.Walk.InReachOf(player.Walk.Position(at), aim, range, -1)
                        || OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true)) != projectileId) return;
                    duration = DefaultAttackSeconds(player, use.Slot, CharacterPlayerStats(player));
                }
            }
            double admittedFrame = LockstepFrameStartOr(player, at);
            if (!TryBeginRangedAttack(player, at, duration, use.SkillId, use.Slot, out var shot, walkAction, stationary)) return;
            using var celestialAttack = BeginCelestialAttack(player, SkillCatalog.FirstSkillId);
            var distiller = await ConsumeMasterDistillerAsync(player, channelled: false,
                still: () => OrdinaryRangedReleaseCurrent(player, shot.Action, epoch), attack: true);
            if (stationary)
            {
                // The release clock belongs to the emitted swing. A refused echo cannot create a shot.
                double start = 0;
                while (OrdinaryRangedReleaseCurrent(player, shot.Action, epoch))
                {
                    bool sent = await SendWorldRecordsResult(player, player.Id, () =>
                    {
                        if (StopLockstepDefaultAttack(player, shot.Action, admittedFrame) is not { } stop) return null;
                        start = stop.Start;
                        return [InstanceProtocol.ActionStarted(player.Id, stop.From.X, stop.From.Y, use.X, use.Y,
                            use.SkillId, use.Slot, use.Flags), InstanceProtocol.ActionEnded(player.Id)];
                    }, $"0x01ab stationary {projectileId} at ({use.X}, {use.Y})",
                        still: () => OrdinaryRangedReleaseCurrent(player, shot.Action, epoch) && !player.Paused);
                    if (sent)
                    {
                        if (!OrdinaryRangedReleaseCurrent(player, shot.Action, epoch)) return;
                        await LaunchOrdinaryRanged(player, aim, duration, shot.Action, epoch, projectileId, use.Slot,
                            shot.CriticalRoll, start, distiller);
                        break;
                    }
                    if (!player.Paused) break;
                    await AreaDelay(player, .016);
                }
                return;
            }
            await ConfirmAndLaunchOrdinaryRanged(player,
                [InstanceProtocol.ActionStarted(player.Id, shot.X, shot.Y, use.X, use.Y, use.SkillId, use.Slot, use.Flags), InstanceProtocol.ActionEnded(player.Id)],
                $"0x01ab ranged attack ({projectileId}) at ({use.X}, {use.Y}) from ({shot.X}, {shot.Y}) (t={at:0.000})",
                aim, duration, shot.Action, epoch, projectileId, use.Slot, shot.CriticalRoll, distiller);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    // The original action guards release only. Once created, an arrow or wand bolt owns the area's flight lifetime.
    // A frozen player (PlayerElementalAilments) or hit recovery cancels an unreleased shot, as a newer action does.
    public static bool OrdinaryRangedReleaseCurrent(Player player, int action, int epoch)
    {
        double now = AreaTime(player);
        return player.ProjectileActive(epoch) && !player.RageRetired && player.PlayerLife > 0 && player.ActionCount == action
            && player.ElementalAilments.ActionFactor(now) > 0 && !player.HitRecovery.Active(now);
    }

    // A pause can win the send gate after an action was accepted. Keep its echo pending rather than releasing an
    // unconfirmed arrow after resume; a later action, death or transfer still cancels it with its original token.
    public static async Task<bool> SendOrdinaryRangedAction(Player player, byte[][] bytes, string? log, int action, int epoch)
    {
        bool sent = false;
        while (!sent && OrdinaryRangedReleaseCurrent(player, action, epoch))
        {
            await SendWorldRecords(player, player.Id, () => bytes, log, still: () =>
            {
                return sent = OrdinaryRangedReleaseCurrent(player, action, epoch) && !player.Paused;
            });
            if (!sent) await AreaDelay(player, 0.016);
        }
        return sent;
    }

    // The runtime schedules the release first, anchored to the accepted input rather than to the send gate; the echo
    // follows. The release guard rechecks the action token, so a cancelled or replaced action creates no projectile.
    public static Task ConfirmAndLaunchOrdinaryRanged(Player player, byte[][] actionBytes, string actionLog, (int X, int Y) aim, double attackSeconds, int action, int epoch,
        string projectileId, ushort sequence, SkillCriticalRoll criticalRoll) =>
        ConfirmAndLaunchOrdinaryRanged(player, actionBytes, actionLog, aim, attackSeconds, action, epoch,
            projectileId, sequence, criticalRoll, MasterDistillerBonus.None);

    public static async Task ConfirmAndLaunchOrdinaryRanged(Player player, byte[][] actionBytes, string actionLog, (int X, int Y) aim, double attackSeconds, int action, int epoch,
        string projectileId, ushort sequence, SkillCriticalRoll criticalRoll, MasterDistillerBonus distiller)
    {
        await LaunchOrdinaryRanged(player, aim, attackSeconds, action, epoch, projectileId, sequence, criticalRoll, swingAt: null, distiller: distiller);
        await SendOrdinaryRangedAction(player, actionBytes, actionLog, action, epoch);
    }

    // A bow or wand releases at the contact of the clip the class ACT's stance pool gives this use: a wand's is the one
    // the native selector picks for the input's sequence (AnimationVariantSelector), a bow's attack1_bow (the item's own).
    public static double OrdinaryRangedContactDelay(Player player, double attackSeconds, string projectileId,
        ushort sequence) => OrdinaryRangedContact(player, attackSeconds, projectileId, sequence).Delay;

    /// <summary>When and from where an ordinary bow or wand shot leaves: the delay to the releasing clip's contact
    /// keyframe, and that keyframe's position in the model's space (the Ranger's attack1_bow: 59.8 units in front at
    /// 127.5 up; the ACT-selected wand clip's tip), or null without rig data for the class or weapon. With
    /// <paramref name="clientClock"/> (a lockstep client), the delay is the client's clip clock's
    /// (<see cref="DefaultAttackClip.ReleaseSeconds"/>), which <c>LockstepShotAt</c> puts on its frame tick.</summary>
    public static (double Delay, ContactPoint? Point) OrdinaryRangedContact(Player player, double attackSeconds,
        string projectileId, ushort sequence, bool clientClock = false)
    {
        string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO") ?? Skills.ClassFor(player.Character.ClassRow).AnimatedObject;
        var profile = AnimationWeaponProfileFor(player);
        if (Animations.TryDefaultAttackClip(ao, profile, sequence, attackSeconds, out var selected))
        {
            double delay = Math.Max(0, clientClock ? selected.ReleaseSeconds(attackSeconds) : selected.ContactSeconds(attackSeconds));
            if (projectileId == OrdinaryRangedAttack.Wand)
                Console.WriteLine($"[gateway] wand release sequence 0x{sequence:x4}: {selected.Stance}/{selected.Animation} " +
                    $"(clip {selected.Index}, contact {selected.ContactMs}/{selected.LengthMs} ms), " +
                    $"attack {attackSeconds:0.000000} s, release after {delay:0.000000} s");
            return (delay, selected.Point);
        }
        if (projectileId == OrdinaryRangedAttack.Wand)
            Console.WriteLine($"[gateway] WARNING: missing native wand variation metadata for {ao}; using approximate attack1 release");
        return (AttackContactDelay(player, attackSeconds, approach: false), Animations.AttackContactPoint(ao, profile));
    }

    // Ranged release has no walk-in offset or melee early-hit clamp: the shot is scheduled on the projectile runtime
    // at the weapon's contact and resolved there (Projectiles/Program.ProjectileRanged.cs). The use's critical roll was
    // captured at acceptance and travels with the shot. The contact counts from swingAt when the swing began before now
    // (a lockstep walk-up's goal frame), else from now.
    public static Task LaunchOrdinaryRanged(Player player,
        (int X, int Y) aim, double attackSeconds, int action, int epoch, string projectileId, ushort sequence,
        SkillCriticalRoll criticalRoll, double? swingAt = null) =>
        ScheduleOrdinaryRanged(player, aim, attackSeconds, action, epoch, projectileId, sequence, criticalRoll,
            swingAt, MasterDistillerBonus.None);

    public static Task LaunchOrdinaryRanged(Player player,
        (int X, int Y) aim, double attackSeconds, int action, int epoch, string projectileId, ushort sequence,
        SkillCriticalRoll criticalRoll, double? swingAt, MasterDistillerBonus distiller) =>
        ScheduleOrdinaryRanged(player, aim, attackSeconds, action, epoch, projectileId, sequence, criticalRoll,
            swingAt, distiller);
}

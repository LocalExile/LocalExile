using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
using static Game;

/// <summary>
/// Brutus, Lord Incarcerator's chain hook (2395). The kit's hook is a ranged attack whose contact this module owns: it
/// registers a <see cref="MonsterKitHooks.ContactOwner"/> so the native swing lands nothing (no hit, evasion roll or
/// on-hit trigger), and resolves the hit itself at the clip's contact, halfway through the cast. The chain flies from
/// where the boss stood along the line to where the target stood, so a target that stepped more than
/// <see cref="LateralEscape"/> cells off that line, stood behind the throw, or left the chain's reach, is missed; a hit
/// deals the skill's own scaled attack and drags the target to the boss, with movement input held off it while the
/// chain pulls.
/// </summary>
static class BrutusHookPolish
{
    const int HookEffect = 2395;
    // GrantedEffect 2395 carries attack_speed_+% = -15 (0.85x), and client HookIn plays a 1.033 s retract after HookOut.
    const double HookSpeedFactor = 0.85, HookRetractSeconds = 1.033;

    // The chain's own hit test and drag: a fixed throw speed, so a longer pull takes longer over more steps, and a long
    // pull hesitates briefly at its middle. The recovery keeps every movement input off the target during the drag.
    const double PullDistance = 6, HitRadius = 3, PullReachBonus = 20, LateralEscape = 20;
    const double DragSpeed = 200, StepTargetSeconds = 0.05, MidPauseSeconds = 0.2, LongDrag = 30, StepCountScale = 3;
    const double MinDragSeconds = 0.3, MaxDragSeconds = 1.5, RecoveryMarginSeconds = 0.25;
    const int MinSteps = 6, MaxSteps = 120;

    sealed record Cast(uint MonsterId, int Action, int Epoch, (int X, int Y) BossFrom, (int X, int Y) Aim);

    // One cast per player: a hook is in flight only while its own cast is (the boss has one target at a time).
    static readonly RuleTable<Player, Cast> Casts = new();

    public static IDisposable Register()
    {
        var lives = MonsterKitHooks.AddActionLifecycleObserver(OnAction);
        var contacts = MonsterKitHooks.AddContactOwner(OwnsHookContact);
        return new Registrations(lives, contacts);
    }

    sealed class Registrations(IDisposable first, IDisposable second) : IDisposable
    {
        public void Dispose()
        {
            first.Dispose();
            second.Dispose();
        }
    }

    static bool IsBrutus(SpawnedMonster monster) => monster.Variety?.Id == BossKits.BrutusVariety;

    /// <summary>Only Brutus's own hook: seventeen varieties share effect 2395, and every other one keeps its native hit.</summary>
    static bool OwnsHookContact(Player player, uint monsterId, SpawnedMonster monster, MonsterAttack attack) =>
        attack.Effect == HookEffect && IsBrutus(monster);

    static void OnAction(Player player, uint monsterId, SpawnedMonster monster, int effect,
        MonsterKitHooks.ActionLifecyclePhase phase, double now)
    {
        if (phase != MonsterKitHooks.ActionLifecyclePhase.Started || !IsBrutus(monster)) return;
        if (effect is HookEffect or BossKits.BrutusMultiSlamEffect or BossKits.BrutusGroundSlamEffect)
            StopMovingForStationaryAttack(player, monsterId, monster, effect, now);
        if (effect != HookEffect) return;
        if (monster.Kit.FirstOrDefault(k => k.Effect == HookEffect) is not { } entry) return;
        double factor = MonsterActionFactor(monster, now);
        if (factor <= 0) return;
        int action = monster.ActionGeneration;
        double swingSeconds = MonsterSwingSeconds(player, monster, now);
        double baseSwing = swingSeconds > 0 ? swingSeconds : entry.Attack.Seconds;
        double fullHookSeconds = (baseSwing + HookRetractSeconds) / HookSpeedFactor / factor;
        monster.BusyUntil = Math.Max(monster.BusyUntil, now + fullHookSeconds + player.LockstepActionTail);
        double contactDelay = baseSwing / HookSpeedFactor / factor * 0.5;
        Casts.AddOrUpdate(player, new Cast(monsterId, action, player.ProjectileEpoch,
            monster.Walk.Position(now), player.Walk.Position(now)));
        // The hook connects at the clip's contact, halfway through the cast, not when the cast ends. The action and the
        // player's epoch are captured with it: a stun/flinch/freeze that cancels the cast, or a death and respawn, lands nothing.
        SendAfter(player, contactDelay, async () =>
        {
            if (!Casts.TryGetValue(player, out var cast) || cast.MonsterId != monsterId || cast.Action != action) return;
            Casts.Remove(player);
            if (!StillCasting(player, monsterId, monster, cast) || InGracePeriod(player)) return;
            await LandHook(player, monsterId, monster, MonsterFrenzyAttackDamage(monster, entry.Attack), cast);
        });
    }

    static void StopMovingForStationaryAttack(Player player, uint monsterId, SpawnedMonster monster, int effect, double now)
    {
        var at = monster.Walk.Position(now);
        bool wasMoving = monster.Walk.Moving(now) || monster.Walk.Destination != at || monster.ClientActionWalkStop is not null;
        monster.Walk.Cancel(now);
        monster.Walk.Teleport(at.X, at.Y, now);
        monster.ClientActionWalkStop = null;
        if (!wasMoving) return;
        int action = monster.ActionGeneration;
        _ = SendStopWalkAsync(player, monsterId, monster, action, at, effect);
    }

    static async Task SendStopWalkAsync(Player player, uint monsterId, SpawnedMonster monster, int action, (int X, int Y) at, int effect)
    {
        try
        {
            await SendWorldRecord(player, monsterId, InstanceProtocol.Teleport(monsterId, at.X, at.Y),
                $"0x01b7 Brutus 0x{monsterId:x} stops moving for effect {effect}",
                still: () => MonsterActionCurrent(player, monsterId, monster, action));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] Brutus stop-walk send failed: {ServerLog.Describe(ex)}");
        }
    }

    static async Task LandHook(Player player, uint monsterId, SpawnedMonster monster, MonsterAttack attack, Cast cast)
    {
        if (!StillCasting(player, monsterId, monster, cast)) return;
        double now = AreaTime(player);
        var boss = monster.Walk.Position(now);
        var target = player.Walk.Position(now);
        // Out of the chain's reach (a little past the skill's own range: the chain flies on after the cast).
        if (Dist(boss, target) > attack.Range + PullReachBonus) return;
        // The chain flies from where the boss stood along the line to where the target stood: only a sidestep dodges it,
        // and a target behind the throw is out of its way.
        double dx = cast.Aim.X - cast.BossFrom.X, dy = cast.Aim.Y - cast.BossFrom.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.5) (dx, dy) = (1, 0);
        else (dx, dy) = (dx / length, dy / length);
        double rx = target.X - cast.BossFrom.X, ry = target.Y - cast.BossFrom.Y;
        if (rx * dx + ry * dy < 0) return;
        if (Math.Abs(rx * dy - ry * dx) > LateralEscape) return;
        if (!MinionHasClearShot(player, boss, target, targetRadius: 1)) return;
        if (ServerTrace.Skills)
            Console.WriteLine($"[gateway] {player.Connection.Remote} Brutus hook lands on the player at ({target.X},{target.Y})");
        bool landed = await MonsterDetachedAreaHit(player, monsterId, monster, attack with { Use = null, NoContact = false },
            target, HitRadius, player.NextActionSequence(), () => StillCasting(player, monsterId, monster, cast),
            pathFrom: null, reaveFrom: null, hitOnce: null);
        // Only a landed hit pulls; an evaded or out-of-radius miss must not stun or drag.
        if (!landed || !StillCasting(player, monsterId, monster, cast) || InGracePeriod(player)) return;
        now = AreaTime(player);
        boss = monster.Walk.Position(now);
        target = player.Walk.Position(now);
        // Already within melee pull distance (e.g. dashed in during windup): keep the hit without pushing backward.
        if (Dist(boss, target) <= PullDistance) return;
        // Drag instead of snapping: hit recovery keeps movement off the player, and the client gets the same recovery
        // packet the engine sends for a stunning hit, so its own prediction stops walking too.
        var pull = RingSpot(player, boss, Math.Atan2(target.Y - boss.Y, target.X - boss.X), PullDistance);
        double distance = Dist(target, pull);
        double seconds = Math.Clamp(distance / DragSpeed, MinDragSeconds, MaxDragSeconds);
        int steps = Math.Clamp((int)Math.Round(seconds / StepTargetSeconds * StepCountScale), MinSteps, MaxSteps);
        double stepSeconds = seconds / steps;
        double pause = distance >= LongDrag ? MidPauseSeconds : 0;
        double hold = seconds + pause + RecoveryMarginSeconds;
        if (!player.HitRecovery.Begin(now, (float)hold))
        {
            // The hit's own stun is already running: restart its window so the chain holds its target for the whole drag.
            player.HitRecovery.Clear();
            player.HitRecovery.Begin(now, (float)hold);
        }
        await SendPlayerHitRecovery(player, new PlayerRecoveryIntent(
            player.ProjectileEpoch, player.ActionCount, player.HitRecovery.Until, (float)hold));
        // The boss holds still until the chain has dragged its target in.
        monster.Walk.Cancel(now);
        monster.BusyUntil = Math.Max(monster.BusyUntil, now + hold + 0.1);
        bool stopped = false;
        var prev = target;
        for (int step = 1; step <= steps; step++)
        {
            int index = step;
            double when = index * stepSeconds + (index > steps / 2 ? pause : 0);
            SendAfter(player, when, async () =>
            {
                if (stopped || !StillCasting(player, monsterId, monster, cast) || InGracePeriod(player))
                {
                    stopped = true;
                    return;
                }
                double part = (double)index / steps;
                int x = (int)Math.Round(target.X + (pull.X - target.X) * part);
                int y = (int)Math.Round(target.Y + (pull.Y - target.Y) * part);
                // Trace every cell between steps so multi-cell drags cannot tunnel across thin walls or quest barriers.
                if (ProjectileGeometry.TraceGrid(new(prev.X, prev.Y), new(x, y),
                    (cx, cy) => (cx != prev.X || cy != prev.Y)
                        && (!player.Layout.WalkableFor(cx, cy, 1) || player.Barrier.Contains((cx, cy)))) is not null)
                {
                    stopped = true;
                    return;
                }
                prev = (x, y);
                player.Walk.Teleport(x, y, AreaTime(player));
                await SendWorldRecord(player, player.Id, InstanceProtocol.Teleport(player.Id, x, y), null);
            });
        }
    }

    /// <summary>The player is alive and the same area still holds the boss under the same id (a death, a transfer or an
    /// area change stops every later step).</summary>
    static bool CanAct(Player player, uint monsterId, SpawnedMonster monster) =>
        player.PlayerLife > 0 && MonsterPresent(player, monsterId, monster);

    /// <summary>The cast that placed this hook is still the boss's current action and the player's epoch is unchanged: a
    /// stun, a flinch or a respawn between the start and the contact cancels the chain.</summary>
    static bool StillCasting(Player player, uint monsterId, SpawnedMonster monster, Cast cast) =>
        CanAct(player, monsterId, monster)
        && player.ProjectileActive(cast.Epoch)
        && MonsterActionCurrent(player, monsterId, monster, cast.Action)
        && MonsterActionFactor(monster, AreaTime(player)) > 0;
}

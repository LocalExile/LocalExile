using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
using static Game;

/// <summary>
/// Brutus, Lord Incarcerator's chain hook (2395). The kit's hook is a clip-only action (NoContact): the client plays the
/// cast and the engine lands nothing, so this module resolves the hit. It remembers where the boss and the target stood as
/// the cast started, and at the clip's contact (halfway through the cast) the hook lands only if the target did not step
/// aside off the boss-to-aim line by more than <see cref="LateralEscape"/> cells and is still within the hook's reach. A
/// landed hook deals the skill's damage and drags the target to the boss; a sidestep or a retreat misses entirely.
/// </summary>
static class BrutusHookPolish
{
    const int HookEffect = 2395;

    // The drag: a fixed throw speed, so a longer pull takes longer over more steps, and a long pull hesitates briefly at
    // its middle. The recovery keeps every movement input off the target while the chain is pulling.
    const double PullDistance = 6, HitRadius = 3, PullReachBonus = 20, LateralEscape = 20;
    const double DragSpeed = 200, StepSeconds = 0.05, MidPauseSeconds = 0.2, LongDrag = 30, StepCountScale = 3;
    const double MinDragSeconds = 0.3, MaxDragSeconds = 1.5, RecoveryMarginSeconds = 0.25;
    const int MinSteps = 6, MaxSteps = 120;

    sealed record Cast(uint MonsterId, (int X, int Y) BossFrom, (int X, int Y) Aim);

    // One cast per player: a hook is in flight only while its own cast is (the boss has one target at a time).
    static readonly RuleTable<Player, Cast> Casts = new();

    public static IDisposable Register() => MonsterKitHooks.AddActionLifecycleObserver(OnAction);

    static void OnAction(Player player, uint monsterId, SpawnedMonster monster, int effect,
        MonsterKitHooks.ActionLifecyclePhase phase, double now)
    {
        if (phase != MonsterKitHooks.ActionLifecyclePhase.Started || effect != HookEffect) return;
        if (monster.Kit.FirstOrDefault(k => k.Effect == HookEffect) is not { } entry) return;
        Casts.AddOrUpdate(player, new Cast(monsterId, monster.Walk.Position(now), player.Walk.Position(now)));
        // The hook connects at the clip's contact, halfway through the cast, not when the cast ends.
        SendAfter(player, entry.Attack.Seconds * 0.5, async () =>
        {
            if (!Casts.TryGetValue(player, out var cast) || cast.MonsterId != monsterId) return;
            Casts.Remove(player);
            if (player.Closed || player.LeavingArea || monster.Dead || player.PlayerLife == 0) return;
            await LandHook(player, monster, entry.Attack, cast);
        });
    }

    static async Task LandHook(Player player, SpawnedMonster monster, MonsterAttack attack, Cast cast)
    {
        double now = AreaTime(player);
        var boss = monster.Walk.Position(now);
        var target = player.Walk.Position(now);
        // Out of the chain's reach (a little past the skill's own range: the chain flies on after the cast).
        if (Dist(boss, target) > attack.Range + PullReachBonus) return;
        // The chain flies from where the boss stood along the line to where the target stood: only a sidestep dodges it.
        double dx = cast.Aim.X - cast.BossFrom.X, dy = cast.Aim.Y - cast.BossFrom.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.5) (dx, dy) = (1, 0);
        else (dx, dy) = (dx / length, dy / length);
        if (Math.Abs((target.X - cast.BossFrom.X) * dy - (target.Y - cast.BossFrom.Y) * dx) > LateralEscape) return;
        if (ServerTrace.Skills)
            Console.WriteLine($"[gateway] {player.Connection.Remote} Brutus hook lands on the player at ({target.X},{target.Y})");
        // The kit's hook attack carries no damage (its engine contact only plays the clip), so the hit is the skill's
        // own attack built from the tables: its damage and its tags decide mitigation and ailments.
        var hit = BossKits.AttackFor(player, monster.Variety!, monster.Level, HookEffect, attack.SkillId);
        await MonsterDetachedAreaHit(player, cast.MonsterId, monster, hit with { Use = null, NoContact = false },
            target, HitRadius, player.NextActionSequence(), () => !monster.Dead && !player.Closed);
        // Drag instead of snapping: hit recovery keeps movement off the player, and the client gets the same recovery
        // packet the engine sends for a stunning hit, so its own prediction stops walking too.
        var pull = RingSpot(player, boss, Math.Atan2(target.Y - boss.Y, target.X - boss.X), PullDistance);
        double distance = Dist(target, pull);
        double seconds = Math.Clamp(distance / DragSpeed, MinDragSeconds, MaxDragSeconds);
        int steps = Math.Clamp((int)Math.Round(seconds / StepSeconds * StepCountScale), MinSteps, MaxSteps);
        double stepSeconds = seconds / steps;
        double pause = distance >= LongDrag ? MidPauseSeconds : 0;
        double hold = seconds + pause + RecoveryMarginSeconds;
        player.HitRecovery.Begin(now, (float)hold);
        await SendPlayerHitRecovery(player, new PlayerRecoveryIntent(
            player.ProjectileEpoch, player.ActionCount, player.HitRecovery.Until, (float)hold));
        // The boss holds still until the chain has dragged its target in.
        monster.Walk.Cancel(now);
        monster.BusyUntil = Math.Max(monster.BusyUntil, now + hold + 0.1);
        for (int step = 1; step <= steps; step++)
        {
            int index = step;
            double when = index * stepSeconds + (index > steps / 2 ? pause : 0);
            SendAfter(player, when, async () =>
            {
                if (player.Closed || player.LeavingArea) return;
                double part = (double)index / steps;
                int x = (int)Math.Round(target.X + (pull.X - target.X) * part);
                int y = (int)Math.Round(target.Y + (pull.Y - target.Y) * part);
                player.Walk.Teleport(x, y, AreaTime(player));
                await SendWorldRecord(player, player.Id, InstanceProtocol.Teleport(player.Id, x, y), null);
            });
        }
    }
}

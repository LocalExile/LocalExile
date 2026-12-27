using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

public static partial class Game
{
    // An effect and its expiry timer have the same owner. A roster gap keeps both,
    // but reusing the connection after its entity was displaced starts neither again.
    sealed class PlayerEffectTable<T> where T : class
    {
        readonly RuleTable<Player.AreaRegistration, T> effects = new();

        public bool TryGetValue(Player player, [NotNullWhen(true)] out T? effect) =>
            effects.TryGetValue(player.Registration.Entity, out effect);

        public T GetValue(Player player, ConditionalWeakTable<Player.AreaRegistration, T>.CreateValueCallback create) =>
            effects.GetValue(player.Registration.Entity, create);

        public void AddOrUpdate(Player player, T effect) => effects.AddOrUpdate(player.Registration.Entity, effect);
        public bool Remove(Player player) => effects.Remove(player.Registration.Entity);

        public IEnumerator<(Player, T)> GetEnumerator()
        {
            foreach (var (entity, effect) in effects)
                if (entity.EntityOwner is { } owner) yield return (owner, effect);
        }
    }

    /// <summary>
    /// Periodic work of one player on the area's timers (Righteous Fire's burn, the totems' casts): <paramref name="work"/>
    /// runs as the player every <paramref name="ms"/> while <paramref name="keep"/> holds, and the timer lapses once it does
    /// not (or the connection closed). A run still sending skips the next.
    /// </summary>
    static void EveryAsPlayer(Player player, int ms, Func<bool> keep,
        Func<Player, Task> work, Func<bool>? needsWork = null, Action? stopped = null)
    {
        int interval = Math.Max(1, (int)Math.Round(ms / (double)Program.FrameMs));
        Task pass = Task.CompletedTask;
        Func<Task> run = () => work(player);
        var owner = player.Registration.Entity;
        InArea(player, a => a.AddPlayerTimer(owner, new AreaTimer
        {
            Interval = interval,
            OnTick = timer =>
            {
                if (player.Closed || player.Registration.Entity != owner || !keep())
                {
                    timer.Cancel();
                    return;
                }
                if (!pass.IsCompleted || !CurrentGameWork || player.LeavingArea || player.Paused
                    || player.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(player, updates)
                    || needsWork?.Invoke() == false) return;
                pass = AsPlayer(player, updates, run);
            },
            OnCancel = stopped,
            Owner = new EntityId(player.Id),
            Source = CombatLifetime,
        }), owner);
    }

    /// <summary>The player's work of every frame of the area (the fixed update): <paramref name="work"/> runs as the player
    /// each frame while <paramref name="keep"/> holds. The work reads the elapsed game time itself.</summary>
    static void EveryFrameAsPlayer(Player player, Func<bool> keep,
        Func<Player, Task> work, Func<bool>? needsWork = null, Action? stopped = null) =>
        EveryAsPlayer(player, Program.FrameMs, keep, work, needsWork, stopped);

    /// <summary>One frame of the area, in seconds.</summary>
    static double FrameSeconds => Program.FrameMs / 1000.0;

    static long AreaDelayFrames(double seconds) =>
        Math.Max(1, (long)Math.Ceiling(Math.Max(0, seconds) * 1000 / Program.FrameMs - 1e-9));

    /// <summary>Runs <paramref name="work"/> once on the area's timers in <paramref name="seconds"/> (an effect's end).</summary>
    static void AfterSeconds(Player player, double seconds, Action work, Action? cancelled = null,
        Player.AreaRegistration? recipient = null)
    {
        long frames = AreaDelayFrames(seconds);
        var owner = recipient ?? player.Registration.Entity;
        var source = CombatLifetime;
        InArea(player, a =>
        {
            if (source is { IsActive: false }) { cancelled?.Invoke(); return; }
            a.AddPlayerTimer(owner, new AreaTimer
            {
                EndFrame = a.Frame + frames,
                OnEnd = _ =>
                {
                    if (!player.Closed && player.Registration.Entity == owner && CurrentGameWork) work();
                    else cancelled?.Invoke();
                },
                OnCancel = cancelled,
                Owner = new EntityId(player.Id),
                Source = source,
            });
        }, owner);
    }

    /// <summary>Runs <paramref name="work"/> once as the player on the area's timers in <paramref name="seconds"/>, while
    /// the player's updates still run.</summary>
    static void AfterAsPlayer(Player player, double seconds, Func<Player, Task> work) =>
        AfterSeconds(player, seconds, () =>
        {
            if (player.LeavingArea || player.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(player, updates)) return;
            _ = AsPlayer(player, updates, () => work(player));
        });

    /// <summary>Waits <paramref name="seconds"/> of the area's time: its frames, which a pause holds. What a rule's script
    /// (a boss fight, a trap, a portal) awaits between its steps; it goes on in the area's frame. A module reload or the
    /// area's end drops the timer and the script with it. Outside running frames (no area yet), real time, as the frames'
    /// own waits (AreaFrames.Wait).</summary>
    public static Task AreaDelay(Player player, double seconds, CancellationToken stopping = default) =>
        AreaDelayCore(player, seconds, stopping, playerOwned: false);

    /// <summary>Runs <paramref name="commit"/> once in the area's frame: after <paramref name="seconds"/> of its time,
    /// or at once when the timer is dropped (a rules reload), where <see cref="AreaDelay"/> never goes on.
    /// For publishing what is already committed.</summary>
    public static void CommitAfter(GameArea area, double seconds, Action<GameArea> commit)
    {
        var source = CombatLifetime;
        if (area.Driven && !area.Owned) area.Defer(Schedule);
        else Schedule(area);

        void Schedule(GameArea here)
        {
            if (source is not { IsActive: true }) { commit(here); return; }
            here.Timers.Add(new AreaTimer
            {
                EndFrame = here.Frame + AreaDelayFrames(seconds),
                Source = source,
                OnEnd = _ => commit(here),
                OnCancel = () => commit(here),
            }, here.Frame);
        }
    }

    static Task PlayerAreaDelay(Player player, double seconds, CancellationToken stopping = default) =>
        AreaDelayCore(player, seconds, stopping, playerOwned: true);

    static Task AreaDelayCore(Player player, double seconds, CancellationToken stopping, bool playerOwned)
    {
        if (!player.Frames.Running)
            return AreaUpdateContext.Value is { } state
                ? state.Schedule.Wait((int)Math.Clamp(Math.Ceiling(Math.Max(0, seconds) * 1000), 0, int.MaxValue), stopping)
                : Task.Delay(TimeSpan.FromSeconds(Math.Max(0, seconds)), stopping);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long frames = AreaDelayFrames(seconds);
        EntityId? owner = playerOwned ? new EntityId(player.Id) : null;
        var registration = playerOwned ? player.Registration.Entity : null;
        AreaTimer? scheduled = null;
        CancellationTokenRegistration reg = default;
        if (stopping.CanBeCanceled)
            reg = stopping.Register(() => { done.TrySetCanceled(stopping); Volatile.Read(ref scheduled)?.Cancel(); });
        InArea(player, a =>
        {
            if (stopping.IsCancellationRequested || (playerOwned && player.Closed)) { reg.Dispose(); return; }
            Volatile.Write(ref scheduled, ScheduleAreaDelay(a, frames, done, reg, owner, registration, CombatLifetime));
            if (stopping.IsCancellationRequested) Volatile.Read(ref scheduled)?.Cancel();
        }, registration);
        return done.Task;
    }

    // Separate closure scope so the timer's OnEnd/OnCancel delegates never hoist Player from AreaDelayCore's InArea callback.
    static AreaTimer ScheduleAreaDelay(GameArea area, long frames, TaskCompletionSource done,
        CancellationTokenRegistration reg, EntityId? owner, Player.AreaRegistration? registration, object? source)
    {
        var timer = new AreaTimer
        {
            EndFrame = area.Frame + frames,
            OnEnd = _ => { reg.Dispose(); done.TrySetResult(); },
            OnCancel = reg.Dispose,
            Owner = owner,
            Source = source,
        };
        return registration is null ? area.Timers.Add(timer, area.Frame) : area.AddPlayerTimer(registration, timer);
    }

    // In the area's frame, once its world exists (a player's updates start before the frames' first member joined): at once
    // when this is the frame (a timer added now counts from this frame, not the next one).
    static void InArea(Player player, Action<GameArea> work, Player.AreaRegistration? effect = null)
    {
        if (player.Frames.Area is { Owned: true } owned) work(owned);
        else
        {
            void Queue(GameArea area)
            {
                if (effect is null) area.Defer(work);
                else area.DeferPlayerEffect(new(player.Id), effect, work);
            }
            if (player.Frames.Area is { } area) Queue(area);
            else _ = player.Frames.AreaReady.ContinueWith(t => Queue(t.Result),
                TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously);
        }
    }

    /// <summary>The seconds each run of <see cref="EveryAsPlayer"/> at <paramref name="ms"/> stands for.</summary>
    static double EverySeconds(int ms) => Math.Max(1, (int)Math.Round(ms / (double)Program.FrameMs)) * Program.FrameMs / 1000.0;
}

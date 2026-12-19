using GameServer.Core.Diagnostics;

/// <summary>
/// The monsters' damage over time (ignites, bleeds, poisons, contagions, essence drains) stepped once per world frame
/// as a native <see cref="World.Effects"/> (<see cref="ITimedEffect"/>) inside <see cref="World.Step"/>.
/// </summary>
public static partial class Game
{
    public static bool AreaRunsGame(Player player) => AreaSetup.Runs(player);

    public static void StartMonsterDamageOverTime(World area, Player player, object source) =>
        area.Effects.Add(new MonsterDotWorldEffect(area, player.Frames, source));

    sealed class MonsterDotWorldEffect(World area, AreaFrames frames, object source) : ITimedEffect
    {
        bool running;
        public bool Active => true;
        public bool Dead => false;
        public object? Source => source;

        public void Update(float dt)
        {
            if (running
                || !(area.HasActiveDots || HasFrigidBondDamage(area) || HasSearingBondDamage(area) || HasPestilentDamage(area)
                    || HasSoulrendDamage(area) || HasDarktongueKissDamage(area) || HasFleshrendDamage(area) || HasBlightDamage(area) || HasScorchingRayDamage(area)
                    || HasTrarthusBurn(area) || HasConflagrationBurn(area) || HasCorruptedBloodDamage(area) || HasBloodSpellDamage(area))
                || !CurrentGameWork || frames.View is not { } view || view.Closed || view.LeavingArea
                || view.Paused || !view.Connection.PlayerSent || view.PlayerUpdatesState is not PlayerUpdatesState updates
                || !PlayerUpdatesCurrent(view, updates)) return;
            running = true;
            _ = RunMonsterDotPass(view, updates);
        }

        async Task RunMonsterDotPass(Player view, PlayerUpdatesState updates)
        {
            try
            {
                UseAiView(view, updates);
                long td0 = System.Diagnostics.Stopwatch.GetTimestamp();
                if (area.ActiveIgniteMonsters.Count != 0) await BurnIgnited(view);
                long td1 = System.Diagnostics.Stopwatch.GetTimestamp();
                if (area.ActiveBleedMonsters.Count != 0) await BleedMonsters(view);
                long td2 = System.Diagnostics.Stopwatch.GetTimestamp();
                if (area.ActivePoisonMonsters.Count != 0) await TickPoisons(view);
                if (area.ActiveLeechReflectionMonsters.Count != 0) await TickPoisons(view, leechReflection: true);
                long td3 = System.Diagnostics.Stopwatch.GetTimestamp();
                if (HasCorruptedBloodDamage(area)) await TickMonsterCorruptedBlood(view);
                if (area.ActiveDecayMonsters.Count != 0) await TickMonsterDecays(view);
                if (HasFrigidBondDamage(area)) await TickFrigidBondDamage(view);
                if (HasSearingBondDamage(area)) await TickSearingBondDamage(view);
                if (HasTrarthusBurn(area)) await TickTrarthusBurn(view);
                if (HasConflagrationBurn(area)) await TickConflagrationBurn(view);
                await TickContagions(view);
                if (area.ActiveEssenceDrains.Count != 0) await TickEssenceDrains(view);
                double tdMs = System.Diagnostics.Stopwatch.GetElapsedTime(td0).TotalMilliseconds;
                if (ServerTrace.Budget && tdMs >= 12.0)
                    Console.WriteLine($"[dot-slow] total={tdMs:0}ms (ign={System.Diagnostics.Stopwatch.GetElapsedTime(td0, td1).TotalMilliseconds:0}, bld={System.Diagnostics.Stopwatch.GetElapsedTime(td1, td2).TotalMilliseconds:0}, psn={System.Diagnostics.Stopwatch.GetElapsedTime(td2, td3).TotalMilliseconds:0}, rest={System.Diagnostics.Stopwatch.GetElapsedTime(td3).TotalMilliseconds:0})");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
            catch (Exception ex) { Console.WriteLine($"[gateway] {view.Connection.Remote} area damage pass failed: {ServerLog.Describe(ex)}"); }
            finally { running = false; }
        }
    }
}

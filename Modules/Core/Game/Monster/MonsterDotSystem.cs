/// <summary>
/// The monsters' damage over time (ignites, bleeds, poisons, contagions, essence drains) ticks once for the area, every
/// frame, instead of on the tick of the area's first player (which stopped while that player paused or left).
/// The tick still sends and credits as that player (the area's view), as a task of theirs; the next waits for it.
/// </summary>
public static partial class Game
{
    public static bool AreaRunsGame(Player player) => AreaSetup.Runs(player);

    static bool HasIndexedChaosDamage(GameArea area) =>
        HasPestilentDamage(area) || HasSoulrendDamage(area) || HasDarktongueKissDamage(area)
        || HasFleshrendDamage(area) || HasBlightDamage(area) || HasScorchingRayDamage(area) || HasBloodSpellDamage(area);

    static bool HasMonsterDamageOverTime(GameArea a, MonsterActivity activity) =>
        a.ActiveIgniteMonsters.Count != 0 || a.ActiveBleedMonsters.Count != 0 || a.ActivePoisonMonsters.Count != 0
        || a.ActiveLeechReflectionMonsters.Count != 0 || a.ActiveDecayMonsters.Count != 0
        || activity.Contagions.Count != 0 || activity.Drains.Count != 0 || HasIndexedChaosDamage(a)
        || HasFrigidBondDamage(a) || HasSearingBondDamage(a) || HasTrarthusBurn(a) || HasConflagrationBurn(a)
        || HasCorruptedBloodDamage(a);

    public static void StartMonsterDamageOverTime(GameArea area, Player player, object source)
    {
        var frames = player.Frames;
        var running = new System.Runtime.CompilerServices.StrongBox<bool>();
        area.Systems.Add("monster damage over time", AreaPhase.Ailments, a =>
        {
            var activity = Activities.GetOrCreateValue(a);
            foreach (uint id in activity.HitTargets)
                if (a.Monsters.TryGetValue(id, out var m)) activity.ObserveDots(id, m);
            activity.HitTargets.Clear();
            if (running.Value || !HasMonsterDamageOverTime(a, activity)
                || !CurrentGameWork || frames.View is not { } view || view.Closed || view.LeavingArea
                || view.Paused || !view.Connection.PlayerSent || view.PlayerUpdatesState is not PlayerUpdatesState updates
                || !PlayerUpdatesCurrent(view, updates)) return;
            running.Value = true;
            _ = RunMonsterDotPass(view, updates, running);
        }, source: source);
    }

    static async Task RunMonsterDotPass(Player view, PlayerUpdatesState updates,
        System.Runtime.CompilerServices.StrongBox<bool> running)
    {
        try
        {
            await AsPlayer(view, updates, async () =>
            {
                await BurnIgnited(view);
                await BleedMonsters(view);
                await TickPoisons(view);
                await TickPoisons(view, leechReflection: true);
                await TickMonsterCorruptedBlood(view);
                await TickMonsterDecays(view);
                await TickFrigidBondDamage(view);
                await TickSearingBondDamage(view);
                await TickTrarthusBurn(view);
                await TickConflagrationBurn(view);
                var activity = Activities.GetOrCreateValue(view.Area);
                if (activity.Contagions.Count != 0 || HasIndexedChaosDamage(view.Area)) await TickContagions(view);
                if (activity.Drains.Count != 0) await TickEssenceDrains(view);
            });
        }
        finally
        {
            running.Value = false;
        }
    }
}

/// <summary>
/// The monsters' damage over time (ignites, bleeds, poisons, contagions, essence drains) ticks once for the area, every
/// frame, instead of on the tick of the area's first player (which stopped while that player paused or left).
/// The tick still sends and credits as that player (the area's view), as a task of theirs; the next waits for it.
/// </summary>
public static partial class Game
{
    public static bool AreaRunsGame(Player player) => AreaSetup.Runs(player);

    public static void StartMonsterDamageOverTime(GameArea area, Player player, object source)
    {
        var frames = player.Frames;
        var running = new System.Runtime.CompilerServices.StrongBox<bool>();
        area.Systems.Add("monster damage over time", AreaPhase.Ailments, a =>
        {
            if (running.Value
                || !(a.HasActiveDots || SkillDots.TryGetValue(a, out var skills) && skills.Count != 0 || HasFrigidBondDamage(a) || HasSearingBondDamage(a) || HasPestilentDamage(a)
                    || HasSoulrendDamage(a) || HasDarktongueKissDamage(a) || HasFleshrendDamage(a) || HasBlightDamage(a) || HasScorchingRayDamage(a)
                    || HasTrarthusBurn(a) || HasConflagrationBurn(a) || HasCorruptedBloodDamage(a) || HasBloodSpellDamage(a))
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
                await TickSkillDots(view);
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
                await TickContagions(view);
                await TickEssenceDrains(view);
            });
        }
        finally
        {
            running.Value = false;
        }
    }
}

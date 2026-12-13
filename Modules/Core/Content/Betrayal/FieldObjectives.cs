using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string FailedKey = "Betrayal.failed";

    internal Task Died(Player player)
    {
        // Death can be reported by a monster action inside the area's tick. Defer world
        // changes until the runner's next frame and never let a guest fail the owner's job.
        var all = AllOf(player);
        if (all.Length > 0 && all[0].Run.Plan is { Job: Job.Intervention, Raid: null, MastermindStage: 0 }
            && all.Any(l => l.Run.Current == BetrayalRun.Stage.Fight) && Owner(player) == player)
            player.Instance.ContentState.TryAdd(FailedKey, "1");
        return CancelInteractions(player);
    }

    // QuestStates 408, 416, 425 and 434 use FailedAll for the last active mission.
    static async Task FailureFlags(Player player, Job job, bool owner)
    {
        List<string> flags = ["BetrayalEncounterFailed"];
        if (owner)
        {
            flags.Add("BetrayalOwner");
            if (MapRunOf(player) != null)
            {
                flags.Add("JunMission-Received");
                flags.Add("JunMission-FailedAll");
                flags.Add(job switch
                {
                    Job.Intervention => "JunMission-FailedGank",
                    Job.Research => "JunMission-FailedLab",
                    _ => "JunMission-FailedCart",
                });
            }
        }
        string[] clear = [.. new[] { ChoicesReadyFlag, StartedFlag }.Where(f => ClientHasQuestFlag(player, f))];
        if (clear.Length > 0) await SetQuestFlags(player, clear, on: false);
        flags.RemoveAll(f => ClientHasQuestFlag(player, f));
        if (flags.Count > 0) await SetQuestFlags(player, flags);
    }

    async Task Retreat(Player player, Live[] all)
    {
        var job = all[0].Run.Plan.Job;
        player.Instance.ContentState.TryAdd(FailedKey, "1");
        int locked = 0;
        try
        {
            // Do not leave a partially failed mission visible if a member is busy.
            for (; locked < all.Length; locked++)
                if (!all[locked].Gate.Wait(0)) return; // retry next frame
            await AdvanceBeams(player, all[0], AreaTime(player), false);
            foreach (var live in all)
            {
                var run = live.Run;
                if (run.Current == BetrayalRun.Stage.Done) continue;
                run.Retreat();
                await DismissGear(player, run);
                await ClearGuards(player, live);
                if (run.Choice != 0)
                {
                    await SendWorldRemoval(player, run.Choice, "remove failed Syndicate choice");
                    run.Choice = 0;
                }
                if (run.Portal != 0) await SendWorldRemoval(player, run.Portal, "remove Syndicate portal");
                await Leave(player, live);
                run.Member = 0;
                run.MemberBody = null;
                Persist(player, live);
            }
        }
        finally { while (locked > 0) all[--locked].Gate.Release(); }
        if (job == Job.Intervention && AssassinationRules is { } row)
            await Broadcast(player, InstanceRulesets.Data(row, [0]), "0x02c9 JobAssassinationRules 0");
        var owner = Owner(player);
        foreach (var client in Clients(player))
        {
            await CancelInteractions(client);
            await FailureFlags(client, job, client == owner);
        }
        Console.WriteLine($"[betrayal] {job} failed");
    }
}

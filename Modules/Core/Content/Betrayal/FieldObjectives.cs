using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string FailedKey = "Betrayal.failed", NoActor = "no-actor";

    const string Abandoned = "safehouse-abandoned";

    static void MarkFailed(Player player, string reason, bool markHosted = false)
    {
        bool first = player.Instance.ContentState.TryAdd(FailedKey, reason);
        BetrayalReceipts.Fail(player, markHosted: first && markHosted);
    }

    // Opening a replacement Jun raid invalidates an earlier claim. The owner
    // can return through an old portal, or still have a confirmation open.
    // Once executed, the claim has already been spent and its caches stay valid.
    static bool CheckRaidClaim(Player owner, BetrayalRun run, BetrayalBoard? board = null)
    {
        if (run.Plan.Raid is not { Invited: false } raid || run.Current >= BetrayalRun.Stage.Chosen
            || (board ?? BetrayalBoard.Load(owner)).Owns(raid)) return true;
        MarkFailed(owner, Abandoned);
        return false;
    }

    public Task PlayerDied(Player player)
    {
        // A death can occur inside a monster action. Commit the outcome immediately,
        // then let the area runner remove all members together on its next frame.
        var all = AllOf(player);
        if (all.Length > 0 && all[0].Run.OnInterventionDeath(all.Any(l => l.Reinforcement && l.Run.Current == BetrayalRun.Stage.Fight)))
            MarkFailed(player, "1", markHosted: all.All(l => l.Run.Plan.Raid == null));
        return CancelInteractions(player);
    }

    // QuestStates 408, 416, 425 and 434 use FailedAll for the last active mission.
    static async Task FailureFlags(Player player, Job job, bool owner)
    {
        List<string> flags = [FailedFlag];
        if (owner)
        {
            flags.Add("BetrayalOwner");
            if (player.Instance.ContentState.GetValueOrDefault(FailedKey) == Abandoned)
                flags.Add("JunMission-SafehouseAbandoned"); // QuestStates 445
            else if (MapRunOf(player) != null)
            {
                flags.Add("JunMission-Received");
                flags.Add("JunMission-FailedAll");
                // There is no JunMission-FailedFort. FailedAll covers that tracker.
                if (job == Job.Intervention) flags.Add("JunMission-FailedGank");
                if (job == Job.Research) flags.Add("JunMission-FailedLab");
                if (job == Job.Transportation) flags.Add("JunMission-FailedCart");
            }
            else
            {
                // Campaign failure: clear stale JunMission-Received/Seen* flags rather than setting map-only FailedAll.
                string suffix = job switch
                {
                    Job.Fortification => "Fort", Job.Intervention => "Gank", Job.Research => "Lab", _ => "Cart",
                };
                string[] stale = [.. new[] { "JunMission-Received", "JunMission-Seen" + suffix, "JunMission-EnteredLab" }
                    .Where(f => ClientHasQuestFlag(player, f))];
                if (stale.Length > 0) await SetQuestFlags(player, stale, on: false);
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
        MarkFailed(player, "1", markHosted: all.All(l => l.Run.Plan.Raid == null));
        int locked = 0;
        try
        {
            // Do not leave a partially failed mission visible if a member is busy.
            for (; locked < all.Length; locked++)
                if (!all[locked].Gate.Wait(0)) return; // retry next frame
            if (all[0].Caravans != null) await AdvanceCaravans(player, all[0], Clients(player), AreaTime(player), clear: true);
            await AdvanceBeams(player, all[0], AreaTime(player), false);
            if (job == Job.Fortification) await ClearFort(player);
            foreach (var live in all)
            {
                var run = live.Run;
                if (run.Current == BetrayalRun.Stage.Done) continue;
                run.Retreat();
                try
                {
                    await DismissGear(player, run);
                    await ClearGuards(player, live);
                    if (run.Choice != 0)
                    {
                        await SendWorldRemoval(player, run.Choice, "remove failed Syndicate choice");
                        run.Choice = 0;
                    }
                    if (run.Portal != 0)
                    {
                        await SendWorldRemoval(player, run.Portal, "remove Syndicate portal");
                        run.Portal = 0;
                    }
                    await RemoveDeparting(player, run, failed: true);
                }
                finally { Persist(player, live); }
            }
            if (all[0].Run.Plan.Raid == null && job == Job.Intervention && AssassinationRules is { } row)
                await Broadcast(player, InstanceRulesets.Data(row, [0]), "0x02c9 JobAssassinationRules 0");
            if (all[0].Run.Plan.Raid == null && job == Job.Research)
                await ClearResearchHud(player, all[0].Run, all[0].ResearchHp);
            if (all[0].Run.Plan.Raid == null && job == Job.Transportation)
                await SyncTransportHud(player, -1f, 0f);
            var owner = Owner(player);
            foreach (var client in Clients(player))
            {
                await CancelInteractions(client);
                await FailureFlags(client, job, client == owner);
            }
            // Done stops the area's ticks. Leave the interrupted retreat retryable
            // until both object cleanup and the party's tracker updates succeeded.
            foreach (var live in all)
                if (live.Run.Advance(BetrayalRun.Stage.Chosen)) Persist(player, live);
        }
        finally { while (locked > 0) all[--locked].Gate.Release(); }
        if (player.Instance.ContentState.GetValueOrDefault(FailedKey) is not (NoActor or Abandoned))
            await SayJun(player, FailureLine(job), "objective lost");
        Console.WriteLine($"[betrayal] {job} failed");
    }

    const string InterventionTaserNetId = "Metadata/Monsters/LeagueBetrayal/BetrayalTaserNet";

    static async Task SpawnInterventionTaserNet(Player player, Live live, (int X, int Y) cell)
    {
        if (Monsters.Find(InterventionTaserNetId) is not { Supported: true } variety) return;
        var run = live.Run;
        var at = player.Layout.Near((cell.X + 5, cell.Y - 4));
        uint id = await SpawnMonster(player, variety, run.Level, MonsterRarity.Normal, at.X, at.Y,
            scripted: true, nonBlocking: true, placement: MonsterPlacement.Established, log: false,
            owned: (_, m) =>
            {
                m.SummonerId = run.Member;
                m.NoRewards = true;
                m.ExcludedFromRemaining = true;
                m.Aggro = true;
            });
        if (id != 0) live.InterventionTaserNetId = id;
    }
}

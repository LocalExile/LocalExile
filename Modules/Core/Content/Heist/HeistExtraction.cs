using GameServer.Core.World;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>Each wing has a single objective and an individual XP claim per escaping party member.
/// The owner secures the selected item on reaching the staging area. Dying in the wing forfeits it.</summary>
static class HeistExtraction
{
    const byte Bag = PlayerInventories.MainInventory;
    static string Choice(HeistContractPlan plan) => $"Heist.choice.{plan.WingIndex}";
    static string Lost(HeistContractPlan plan) => $"Heist.lost.{plan.WingIndex}";
    static string Secured(HeistContractPlan plan) => $"Heist.secured.{plan.WingIndex}";
    static string Paid(HeistContractPlan plan) => $"Heist.paid.{plan.WingIndex}";
    static string Member(HeistContractPlan plan, Player p) => $"Heist.participant.{plan.WingIndex}.{CharacterName(p)}";

    public static bool Taken(Player p, HeistContractPlan plan) => Taken(p.Instance, plan);
    public static bool Taken(InstanceState instance, HeistContractPlan plan) => instance.ContentState.ContainsKey(Choice(plan));

    public static bool NeedsExtraction(InstanceState instance, HeistContractPlan root) =>
        root.Wings.Any(w => instance.HasState(Secured(w))
            && !instance.HasState(Paid(w)) && !instance.HasState(Lost(w)));

    public static bool Take(Player p, HeistContractPlan plan, int index)
    {
        if (!HeistTrip.IsOwner(p) || !p.Instance.ContentState.TryAdd(Choice(plan), index.ToString())) return false;
        foreach (var peer in p.Frames.Players())
            if (peer.PlayerLife > 0 && HeistTrip.WingAt(peer)?.WingIndex == plan.WingIndex)
                p.Instance.SetState(Member(plan, peer));
        p.Instance.SetState(Member(plan, p));
        return true;
    }

    public static void Forfeit(Player p)
    {
        if (HeistTrip.WingAt(p) is not { } plan || !Taken(p, plan)) return;
        p.Instance.ClearState(Member(plan, p));
        if (HeistTrip.IsOwner(p) && !p.Instance.HasState(Secured(plan)))
            p.Instance.SetState(Lost(plan));
    }

    static Item? Owed(Player p, HeistContractPlan plan)
    {
        if (!HeistTrip.IsOwner(p) || p.Instance.HasState(Paid(plan)) || p.Instance.HasState(Lost(plan))
            || !p.Instance.ContentState.TryGetValue(Choice(plan), out var text) || !int.TryParse(text, out int index))
            return null;
        return plan.Quest is not null ? HeistRewards.ContractTarget(p, plan) : HeistWingEncounter.Target(p, plan, index);
    }

    // The 3.29 contract UI compares the area with the character's reveal threshold (0x1404bea40).
    static int RevealLevel(int level) => Math.Clamp((int)(level * 1.142f - 12.9f), 0, 68);

    static void Grant(Player p, HeistContractPlan plan, HeistProgress.ProgressData data)
    {
        var constants = ClientTables.Table("HeistConstants");
        double xp = constants[0].Real("Value") * Math.Pow(constants[1].Real("Value"), plan.AreaLevel - 1)
            + Math.Max(0, plan.AreaLevel - 67) * constants[2].Real("Value");
        if (plan.Blueprint) xp *= constants[3].Real("Value");
        if (!HeistTrip.IsOwner(p)) xp *= constants[4].Real("Value");
        for (int i = 0; i < plan.Wing.Crew.Count; i++)
        {
            byte crew = plan.Wing.Crew[i], job = plan.Wing.Jobs[i].Row;
            if (!HeistTables.TryFindRogueJobSlot(crew, job, out int slot, out _)) continue;
            int index = crew * InstanceHeist.JobSlotsPerRogue + slot;
            double gain = xp * Math.Max(0, 100 + HeistCrew.Bonus(p, plan, Stat.HeistContractNpcExperienceGainPlusPct, crew)
                + HeistCrew.Bonus(p, plan, Stat.HeistContractNpcLockpickingExperienceGainPlusPct + job, crew)) / 100.0;
            data.JobXp[index] = (uint)Math.Min(uint.MaxValue, data.JobXp[index] + Math.Floor(gain));
        }
        if (plan.Blueprint || !HeistTrip.IsOwner(p)) return;
        data.CompletedContracts++;
        if (plan.AreaLevel < RevealLevel(Progression.LevelFor(p.Character.Experience, CharacterStats.LevelStarts))) return;
        int reveals = 1 + HeistCrew.Bonus(p, plan, Stat.MapHeistContractAdditionalRevealsGranted);
        byte Add(byte old) => (byte)Math.Clamp(old + reveals, 0, byte.MaxValue);
        data.WhakanoReveals = Add(data.WhakanoReveals);
        if (plan.Wing.Crew.Contains((byte)1)) data.NilesReveals = Add(data.NilesReveals);
        if (plan.Wing.Crew.Contains((byte)7)) data.GiannaReveals = Add(data.GiannaReveals);
    }

    public static async Task<bool> Collect(Player p, HeistContractPlan run)
    {
        if (p.PlayerLife == 0 || p.LeavingArea || p.Closed || HeistTrip.WingAt(p) is not null) return false;
        bool complete = true;
        foreach (var plan in run.Wings)
        {
            var instance = p.Instance;
            if (!Taken(p, plan) || instance.HasState(Lost(plan)) || !instance.HasState(Member(plan, p))) continue;
            bool owner = HeistTrip.IsOwner(p);
            if (owner) instance.SetState(Secured(plan));
            string claim = owner ? Paid(plan) : Paid(plan) + "." + CharacterName(p);
            if (instance.HasState(claim)) continue;
            var items = ItemsOf(p);
            bool needsItem = owner && HeistQuest.GrantsItem(plan);
            var reward = needsItem ? Owed(p, plan) : null;
            PlayerInventories.Stacking? change = null;
            HeistProgress.ProgressData? progress = null;
            Saves.Atomically(() =>
            {
                if (p.Instance != instance || p.PlayerLife == 0 || p.Closed || p.LeavingArea || instance.HasState(claim)) return;
                if (needsItem && (reward is null || !items.Fits(Bag, reward, ShapeOf)))
                {
                    complete = false;
                    return;
                }
                if (!instance.SetState(claim)) return;
                // Inventories and account progress evict their copies on rollback. Undo the
                // transient receipt too so a secured reward can be claimed again after a failed save.
                Saves.Db.OnRollback(() => instance.ClearState(claim));
                if (reward is not null) change = items.AddStacked(Bag, reward, ShapeOf);
                progress = HeistProgress.Update(p, data => Grant(p, plan, data));
            });
            if (progress is null) continue;
            if (change is not null)
                await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(Bag), items.NextRevision(Bag),
                    change.RemovedIds, change.AddedItems), $"Heist extracted wing {plan.WingIndex}: {ItemsFor(p).ByHash(reward!.TypeHash)?.Name}");
            if (owner && plan.Quest is not null) await HeistQuest.Complete(p, plan);
            await HeistProgress.SendState(p, progress, "Heist wing complete");
        }
        return complete;
    }
}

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

    public static async Task<bool> Take(Player p, HeistContractPlan plan, int index)
    {
        if (!HeistTrip.IsOwner(p) || p.Closed || p.LeavingArea || p.PlayerLife == 0 || Taken(p, plan)) return false;
        var instance = p.Instance;
        var items = ItemsOf(p);
        Item? target = null;
        (byte X, byte Y)? cell = null;
        if (HeistQuest.GrantsItem(plan))
        {
            target = Reward(p, plan, index);
            if (target is null || ShapeOf(target) is not { } shape) return false;
            cell = items.FreeCell(Bag, shape.Width, shape.Height, ShapeOf);
            if (cell is null)
            {
                // Some quest objectives are proximity triggers checked every frame.
                if (index >= 0 || instance.SetState($"Heist.full.{plan.WingIndex}"))
                    await PlayerOf(p).Tell("Make room in your inventory before taking the Heist target.");
                return false;
            }
        }
        // Only a numeric choice (older instances) may materialise an item on exit.
        // New selections carry the same unique claim in the instance and in the bag.
        string key = Choice(plan), claim = target is null ? index.ToString() : $"{index}:{Guid.NewGuid():N}";
        InventoryItem? carried = null;
        if (!Saves.Atomically(() =>
        {
            if (!instance.ContentState.TryAdd(key, claim)) return false;
            Saves.Db.OnRollback(() => instance.ContentState.TryRemove(new KeyValuePair<string, string>(key, claim)));
            if (target is not null && cell is { } at)
                carried = items.Add(Bag, at.X, at.Y, target.WithStolen(true, claim));
            return true;
        })) return false;
        foreach (var peer in p.Frames.Players())
            if (peer.PlayerLife > 0 && !peer.LeavingArea && !peer.Closed && HeistTrip.WingAt(peer)?.WingIndex == plan.WingIndex)
                instance.SetState(Member(plan, peer));
        instance.SetState(Member(plan, p));
        if (carried is not null)
            await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(Bag), items.NextRevision(Bag),
                [], [carried]), $"Heist wing {plan.WingIndex} target carried");
        return true;
    }

    public static void Forfeit(Player p)
    {
        if (HeistTrip.WingAt(p) is not { } plan || !Taken(p, plan)) return;
        p.Instance.ClearState(Member(plan, p));
        if (HeistTrip.IsOwner(p) && !p.Instance.HasState(Secured(plan)))
        {
            p.Instance.SetState(Lost(plan));
            if (plan.Quest != null) HeistQuest.Clear(p.Instance);
        }
    }

    static Item? Reward(Player p, HeistContractPlan plan, int index) =>
        index < 0 ? HeistRewards.ContractTarget(p, plan) : HeistWingEncounter.Target(p, plan, index);

    // A save can fail between reaching safety and releasing the reservation. If the leader
    // disconnects then, leave the already secured choice claimable after removing the bag copy.
    public static void RestoreSecuredChoice(Player p, string reservation)
    {
        int separator = reservation.IndexOf(':');
        if (separator < 1 || !HeistTrip.IsOwner(p) || HeistTrip.Current(p) is not { } run) return;
        foreach (var plan in run.Wings)
            if (p.Instance.HasState(Secured(plan)) && !p.Instance.HasState(Paid(plan)) && !p.Instance.HasState(Lost(plan)))
                p.Instance.ContentState.TryUpdate(Choice(plan), reservation[..separator], reservation);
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
        int chance = HeistCrew.Bonus(p, plan, Stat.HeistContractAdditionalWhakanoIntelligenceChanceOnCompletionPct);
        int extra = chance > 0 && RandomRolls.Chance(chance, 100, AreaRng(p)) ? 1 : 0;
        byte Add(byte old, int bonus = 0) => (byte)Math.Clamp(old + reveals + bonus, 0, byte.MaxValue);
        data.WhakanoReveals = Add(data.WhakanoReveals, extra);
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
            var choice = instance.ContentState[Choice(plan)];
            Item? reward = null;
            PlayerInventories.Stacking? change = null;
            HeistProgress.ProgressData? progress = null;
            Saves.Atomically(() =>
            {
                if (p.Instance != instance || p.PlayerLife == 0 || p.Closed || p.LeavingArea || instance.HasState(claim)) return;
                InventoryItem? carried = null;
                if (needsItem)
                {
                    if (int.TryParse(choice, out int index))
                    {
                        reward = Reward(p, plan, index);
                        if (reward is null || !items.Fits(Bag, reward, ShapeOf)) { complete = false; return; }
                    }
                    else
                    {
                        carried = items.Items(Bag).SingleOrDefault(it => it.Item.Stolen && it.Item.Reservation == choice);
                        if (carried is null) { complete = false; return; }
                        reward = carried.Item.WithStolen(false);
                    }
                }
                if (!instance.SetState(claim)) return;
                // Inventories and account progress evict their copies on rollback. Undo the
                // transient receipt too so a secured reward can be claimed again after a failed save.
                Saves.Db.OnRollback(() => instance.ClearState(claim));
                if (carried is not null)
                {
                    var secured = items.Change(Bag, carried.Id, item => item.Reservation == choice
                        ? reward! : throw new InvalidOperationException("Heist reservation changed during extraction"));
                    if (secured is null) throw new InvalidOperationException("Heist reservation disappeared during extraction");
                    change = new([secured], [], 0);
                }
                else if (reward is not null) change = items.AddStacked(Bag, reward, ShapeOf);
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

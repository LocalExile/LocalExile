using GameServer.Core.World;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>Each wing has one XP claim per escaping party member. Avoiding lockdown can
/// yield several curios, which the owner must still carry out of the wing together.</summary>
static class HeistExtraction
{
    const byte Bag = PlayerInventories.MainInventory;
    // A target picked up from the ground lands in whichever bag has room. Quest items too: the 3.29 client has no
    // quest inventory (Inventories.dat), so a picked-up Quest-component item goes to the main inventory like any other.
    static readonly byte[] Bags = [Bag, PlayerInventories.ExpandedInventory, PlayerInventories.Cursor];
    static string Choice(HeistContractPlan plan) => $"Heist.choice.{plan.WingIndex}";
    static string Lost(HeistContractPlan plan) => $"Heist.lost.{plan.WingIndex}";
    static string Secured(HeistContractPlan plan) => $"Heist.secured.{plan.WingIndex}";
    static string Paid(HeistContractPlan plan) => $"Heist.paid.{plan.WingIndex}";
    static string Member(HeistContractPlan plan, Player p) => $"Heist.participant.{plan.WingIndex}.{CharacterName(p)}";
    static string Claim(Player p, HeistContractPlan plan) =>
        HeistTrip.IsOwner(p) ? Paid(plan) : Paid(plan) + "." + CharacterName(p);

    internal static string? Phase(Player p, HeistContractPlan plan)
    {
        if (p.Instance.HasState(Claim(p, plan))) return "HeistMissionComplete";
        if (p.Instance.HasState(Lost(plan))) return "HeistMissionFailed";
        return CanCollect(p, plan) ? "HeistMissionAcquiredObjective" : null;
    }

    public static bool Taken(Player p, HeistContractPlan plan) => Taken(p.Instance, plan);
    public static bool Taken(InstanceState instance, HeistContractPlan plan) =>
        instance.ContentState.TryGetValue(Choice(plan), out string? list)
            && (!list.EndsWith(',') || instance.HasState(Secured(plan)) || instance.HasState(Lost(plan)));

    // Keep one atomic value per wing. Each entry is a display index with an optional
    // physical item reservation. A trailing empty slot allows another distinct curio.
    // A previous module's single index or reservation already describes a closed list.
    internal static string? Append(string? choices, int index, string claim, bool again)
    {
        if (choices != null && (!choices.EndsWith(',') || choices.Split(',').Any(s =>
            int.TryParse(s.Split(':')[0], out int taken) && taken == index))) return null;
        return choices + claim + (again ? "," : "");
    }

    public static bool NeedsExtraction(InstanceState instance, HeistContractPlan root) =>
        root.Wings.Any(w => instance.HasState(Secured(w))
            && !instance.HasState(Paid(w)) && !instance.HasState(Lost(w)));

    // Once the inventory save commits the wing must consume the display and
    // charge lockdown even if the owner misses the inventory update.
    internal readonly record struct Acquisition(InventoryItem? Carried, (uint Id, WorldItemObject Item)? Dropped = null)
    {
        public Task Present(Player p, HeistContractPlan plan)
        {
            if (Dropped is var (id, ground))
                return ChestAnimations.DropAfterOpen(p, ChestAnimations.ChestDropDelaySeconds, viewer => SendGroundItem(viewer, id, ground,
                    $"Heist wing {plan.WingIndex} target {ItemsFor(p).ByHash(ground.Item.TypeHash)?.Name} falls from its display", justDropped: true),
                    personal: true);
            return Carried is null ? Task.CompletedTask
                : PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(Bag), ItemsOf(p).NextRevision(Bag),
                    [], [Carried]), $"Heist wing {plan.WingIndex} target carried");
        }
    }

    /// <summary>With <paramref name="drop"/>, a display's target falls on the ground there as contraband for the
    /// owner to pick up, so a full inventory never stops the take. A quest item falls private to the owner, and its
    /// pickup sets its grant flag. Without <paramref name="drop"/> it goes straight into the bag.</summary>
    public static async Task<Acquisition?> Take(Player p, HeistContractPlan plan, int index, bool again = false, (int X, int Y)? drop = null)
    {
        if (!HeistTrip.IsOwner(p) || p.Closed || p.LeavingArea || p.PlayerLife == 0 || Taken(p, plan)) return null;
        var instance = p.Instance;
        var items = ItemsOf(p);
        Item? target = null;
        (byte X, byte Y)? cell = null;
        if (HeistQuest.GrantsItem(plan))
        {
            target = Reward(p, plan, index);
            if (target is null || ShapeOf(target) is not { } shape) return null;
            cell = drop is null ? items.FreeCell(Bag, shape.Width, shape.Height, ShapeOf) : null;
            if (cell is null && drop is null)
            {
                // Some quest objectives are proximity triggers checked every frame.
                if (index >= 0 || instance.SetState($"Heist.full.{plan.WingIndex}"))
                    await PlayerOf(p).Tell("Make room in your inventory before taking the Heist target.");
                return null;
            }
        }
        // Only a numeric choice (older instances) may materialise an item on exit.
        // New selections carry the same unique claim in the instance and in the bag.
        string key = Choice(plan), claim = target is null ? index.ToString() : $"{index}:{Guid.NewGuid():N}";
        InventoryItem? carried = null;
        if (!Saves.Atomically(() =>
        {
            var content = instance.ContentState;
            string? previous = content.GetValueOrDefault(key);
            if (instance.HasState(Secured(plan)) || instance.HasState(Lost(plan))
                || Append(previous, index, claim, again && plan.Blueprint) is not { } next) return false;
            if (previous == null ? !content.TryAdd(key, next) : !content.TryUpdate(key, next, previous)) return false;
            Saves.Db.OnRollback(() =>
            {
                if (previous == null) content.TryRemove(new KeyValuePair<string, string>(key, next));
                else content.TryUpdate(key, previous, next);
            });
            if (target is not null && cell is { } at)
                carried = items.Add(Bag, at.X, at.Y, target.WithStolen(true, claim));
            return true;
        })) return null;
        (uint, WorldItemObject)? dropped = null;
        if (target is not null && drop is var (x, y))
        {
            var ground = new WorldItemObject(x, y, target.WithStolen(true, claim));
            dropped = (instance.Ground.Add(ground, p, shared: false), ground);
        }
        foreach (var peer in p.Frames.Players())
            if (peer.PlayerLife > 0 && !peer.LeavingArea && !peer.Closed && HeistTrip.WingAt(peer)?.WingIndex == plan.WingIndex)
                instance.SetState(Member(plan, peer));
        instance.SetState(Member(plan, p));
        return new(carried, dropped);
    }

    /// <summary>The wings a death now loses: the wing the player stands in, if it is in lockdown and not secured.
    /// A wing whose target is taken with the alarm counts too (its choice list has no trailing comma, see
    /// <see cref="Append"/>): the take raises that alarm only after a few awaits. Outside a wing nothing is lost:
    /// the gate out of a wing already settled what was carried out of it. Only the owner's death uses this list; a
    /// party member's death keeps the old rules.</summary>
    internal static IReadOnlyList<HeistContractPlan> LockedDown(Player p, HeistMissionController missions) =>
        p.Instance is not null && HeistTrip.IsOwner(p) && HeistTrip.WingAt(p) is { } wing
            && !p.Instance.HasState(Secured(wing))
            && (missions.For(p, wing).LockdownFinished
                || p.Instance.ContentState.TryGetValue(Choice(wing), out var list) && !list.EndsWith(','))
            ? [wing] : [];

    // Both PlayerDied handlers must judge one death alike, but lockdown can finish while the first one awaits.
    // Whichever handler asks first works the list out and keeps it here with the death's number; the second takes
    // it. A list kept for an earlier death is never handed to a later one.
    sealed class DeathWings { public int Death; public IReadOnlyList<HeistContractPlan>? Wings; }
    static readonly Store<Player, DeathWings> AtDeath = new();

    internal static IReadOnlyList<HeistContractPlan> LockedDownAtDeath(Player p, HeistMissionController missions)
    {
        var kept = AtDeath.GetValue(p, _ => new());
        lock (kept)
            if (kept.Death == p.PlayerDeaths && kept.Wings is { } wings)
            {
                kept.Wings = null;
                return wings;
            }
        var now = LockedDown(p, missions);
        lock (kept)
        {
            kept.Death = p.PlayerDeaths;
            kept.Wings = now;
        }
        return now;
    }

    /// <summary>Whether a contraband reservation is one of this wing's taken targets.</summary>
    internal static bool Claims(Player p, HeistContractPlan plan, string reservation) =>
        p.Instance.ContentState.TryGetValue(Choice(plan), out var list)
            && list.Split(',', StringSplitOptions.RemoveEmptyEntries).Contains(reservation);

    // A death passes `lockedDown` (from LockedDown) and loses exactly those wings, even before their target is taken;
    // before lockdown its dropped target keeps its claim and the wing stays open. A disconnect, a transfer or a
    // party member's death passes null: the player leaves the wing it stands in once its target is taken, and the
    // owner's departure also loses that wing.
    public static bool Forfeit(Player p, IReadOnlyList<HeistContractPlan>? lockedDown = null)
    {
        List<HeistContractPlan> wings = lockedDown is not null ? [.. lockedDown]
            : HeistTrip.WingAt(p) is { } at && p.Instance.ContentState.ContainsKey(Choice(at)) ? [at] : [];
        bool lost = false;
        foreach (var plan in wings)
        {
            p.Instance.ClearState(Member(plan, p));
            if (!HeistTrip.IsOwner(p) || p.Instance.HasState(Secured(plan))) continue;
            lost |= p.Instance.SetState(Lost(plan));
            if (plan.Quest != null) HeistQuest.Clear(p.Instance);
        }
        return lost;
    }

    /// <summary>The owner has the wing's target in hand: taken and, when it is an item, picked up.</summary>
    public static bool Holding(Player p, HeistContractPlan plan) => Taken(p, plan) && CanCollect(p, plan) && Carrying(p, plan);

    static Item? Reward(Player p, HeistContractPlan plan, int index) =>
        index < 0 ? HeistRewards.ContractTarget(p, plan) : HeistWingEncounter.Target(p, plan, index);

    static bool CanCollect(Player p, HeistContractPlan plan) =>
        p.Instance.ContentState.ContainsKey(Choice(plan)) && !p.Instance.HasState(Lost(plan))
            && p.Instance.HasState(Member(plan, p));

    // A reserved target left on the ground (or lost on death) is not carried, and the wing is not secured without it.
    static bool Carrying(Player p, HeistContractPlan plan) =>
        !HeistTrip.IsOwner(p) || !HeistQuest.GrantsItem(plan) || !p.Instance.ContentState.TryGetValue(Choice(plan), out var list)
        || list.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(c => c.Contains(':'))
            .All(c => Find(ItemsOf(p), c) is not null);

    static (byte Row, InventoryItem Item)? Find(PlayerInventories items, string reservation) =>
        Bags.SelectMany(row => items.Items(row).Where(it => it.Item.Stolen && it.Item.Reservation == reservation)
            .Select(it => ((byte, InventoryItem)?)(row, it))).FirstOrDefault();

    // Reaching the gate secures the target, even if the connection drops while
    // sending inventory or crew updates before the extraction save.
    public static void SecureTargets(Player p, HeistContractPlan run)
    {
        if (!HeistTrip.IsOwner(p)) return;
        foreach (var plan in run.Wings)
            if (CanCollect(p, plan) && Carrying(p, plan)) p.Instance.SetState(Secured(plan));
    }

    // A save can fail between reaching safety and releasing the reservation. If the leader
    // disconnects then, leave the already secured choice claimable after removing the bag copy.
    public static bool RestoreSecuredChoice(Player p, string reservation)
    {
        int separator = reservation.IndexOf(':');
        if (separator < 1 || !HeistTrip.IsOwner(p) || HeistTrip.Current(p) is not { } run) return false;
        bool restored = false;
        foreach (var plan in run.Wings)
        {
            if (!p.Instance.HasState(Secured(plan)) || p.Instance.HasState(Paid(plan)) || p.Instance.HasState(Lost(plan))
                || !p.Instance.ContentState.TryGetValue(Choice(plan), out var list)) continue;
            var choices = list.Split(',');
            int i = Array.IndexOf(choices, reservation);
            if (i < 0) continue;
            choices[i] = reservation[..separator];
            restored |= p.Instance.ContentState.TryUpdate(Choice(plan), string.Join(',', choices), list);
        }
        return restored;
    }

    // The 3.29 contract UI compares the area with the character's reveal threshold (0x1404bea40).
    static int RevealLevel(int level) => Math.Clamp((int)(level * 1.142f - 12.9f), 0, 68);

    static void Grant(Player p, HeistContractPlan plan, HeistProgress.ProgressData data, List<InstanceHeist.JobExperience> gains)
    {
        var constants = ClientTables.Table("HeistConstants");
        double xp = constants[0].Real("Value") * Math.Pow(constants[1].Real("Value"), plan.AreaLevel - 1)
            + Math.Max(0, plan.AreaLevel - 67) * constants[2].Real("Value");
        if (plan.Blueprint) xp *= constants[3].Real("Value");
        if (!HeistTrip.IsOwner(p)) xp *= constants[4].Real("Value");
        for (int i = 0; i < plan.Wing.Crew.Count; i++)
        {
            byte crew = plan.Wing.Crew[i], job = plan.Wing.Jobs[i].Row;
            if (!HeistTables.TryFindRogueJobSlot(crew, job, out int slot, out byte maxLevel)
                || !HeistTables.XpThresholds.TryGetValue((job, maxLevel), out uint cap)) continue;
            int index = crew * InstanceHeist.JobSlotsPerRogue + slot;
            uint before = data.JobXp[index];
            if (before >= cap) continue;
            uint jobXp = (uint)ClientTables.Table("HeistJobs")[job].Int("ExperienceGain_StatsKey") + 1;
            double gain = xp * Math.Max(0, 100 + HeistCrew.Bonus(p, plan, Stat.HeistContractNpcExperienceGainPlusPct, crew)
                + HeistCrew.Bonus(p, plan, jobXp, crew)) / 100.0;
            uint after = (uint)Math.Min(cap, before + Math.Floor(gain));
            if (before == after) continue;
            data.JobXp[index] = after;
            gains.Add(new(crew, job, (ushort)Math.Min(ushort.MaxValue, after - before),
                HeistTables.JobLevelFromXp(job, after, maxLevel) > HeistTables.JobLevelFromXp(job, before, maxLevel)));
        }
        if (plan.Blueprint || !HeistTrip.IsOwner(p)) return;
        data.CompletedContracts++;
        if (plan.AreaLevel < RevealLevel(Progression.LevelFor(p.Character.Experience, CharacterStats.LevelStarts))) return;
        int reveals = HeistCrew.Bonus(p, plan, Stat.MapHeistContractAdditionalRevealsGranted);
        int chance = HeistCrew.Bonus(p, plan, Stat.HeistContractAdditionalWhakanoIntelligenceChanceOnCompletionPct);
        int extra = chance > 0 && RandomRolls.Chance(chance, 100, AreaRng(p)) ? 1 : 0;
        byte Add(byte old, int granted) => (byte)Math.Clamp(old + reveals + granted, 0, byte.MaxValue);
        data.WhakanoReveals = Add(data.WhakanoReveals, 1 + extra);
        // Niles' and Gianna's reveals are their perks, so "Rogue Perks are doubled" doubles them.
        if (plan.Wing.Crew.Contains((byte)1))
            data.NilesReveals = Add(data.NilesReveals,
                HeistCrew.Bonus(p, plan, Stat.HeistNpcContractGeneratesNilesIntelligence, 1));
        if (plan.Wing.Crew.Contains((byte)7))
            data.GiannaReveals = Add(data.GiannaReveals,
                HeistCrew.Bonus(p, plan, Stat.HeistNpcContractGeneratesGiannaIntelligence, 7));
    }

    /// <summary><paramref name="leaving"/>: the owner is taking the exit portal, so a target not carried out is lost.</summary>
    public static async Task<bool> Collect(Player p, HeistContractPlan run, bool leaving = false)
    {
        if (p.PlayerLife == 0 || p.LeavingArea || p.Closed || HeistTrip.WingAt(p) is not null) return false;
        bool complete = true;
        foreach (var plan in run.Wings)
        {
            var instance = p.Instance;
            if (!CanCollect(p, plan)) continue;
            bool owner = HeistTrip.IsOwner(p);
            if (owner && !instance.HasState(Secured(plan)) && !Carrying(p, plan))
            {
                if (!leaving) continue;
                instance.SetState(Lost(plan));
                if (plan.Quest != null) HeistQuest.Clear(instance);
                continue;
            }
            if (owner) instance.SetState(Secured(plan));
            string claim = Claim(p, plan);
            if (instance.HasState(claim)) continue;
            var items = ItemsOf(p);
            bool needsItem = owner && HeistQuest.GrantsItem(plan);
            List<(byte Row, InventoryItem Item)> carried = [];
            List<(byte Row, InventoryItem Item)> secured = [];
            List<Item> restore = [];
            List<(int Index, uint TypeHash, ushort StackSize, (int Limit, int FullLimit) Limits)> restorePrefetch = [];
            List<(int Limit, int FullLimit)> restoreLimits = [];
            List<string?> names = [];
            PlayerInventories.Stacking? change = null;
            HeistProgress.ProgressData? progress = null;
            List<InstanceHeist.JobExperience> gains = [];
            if (needsItem && instance.ContentState.TryGetValue(Choice(plan), out var prefList))
                foreach (string choice in prefList.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    if (int.TryParse(choice, out int prefIndex) && Reward(p, plan, prefIndex) is { } prefItem)
                        restorePrefetch.Add((prefIndex, prefItem.TypeHash, prefItem.StackSize,
                            PlayerInventories.ResolveStackLimits(prefItem, ShapeOf)));
            Saves.Atomically(() =>
            {
                if (p.Instance != instance || p.PlayerLife == 0 || p.Closed || p.LeavingArea || instance.HasState(claim)) return;
                if (needsItem)
                {
                    var choices = instance.ContentState[Choice(plan)].Split(',', StringSplitOptions.RemoveEmptyEntries);
                    int restorePrefetchAt = 0;
                    foreach (string choice in choices)
                    {
                        if (int.TryParse(choice, out int index))
                        {
                            if (restorePrefetchAt >= restorePrefetch.Count) { complete = false; return; }
                            var pref = restorePrefetch[restorePrefetchAt];
                            if (Reward(p, plan, index) is not { } item
                                || pref.Index != index || pref.TypeHash != item.TypeHash || pref.StackSize != item.StackSize)
                            { complete = false; return; }
                            restore.Add(item);
                            restoreLimits.Add(pref.Limits);
                            restorePrefetchAt++;
                        }
                        else
                        {
                            if (Find(items, choice) is not { } held) { complete = false; return; }
                            carried.Add(held);
                        }
                    }
                }
                if (!instance.SetState(claim)) return;
                // Inventories and account progress evict their copies on rollback. Undo the
                // transient receipt too so a secured reward can be claimed again after a failed save.
                Saves.Db.OnRollback(() => instance.ClearState(claim));
                if (restore.Count > 0)
                {
                    change = items.TryReceive(restore, ShapeOf, [.. restoreLimits]);
                    if (change is null)
                    {
                        instance.ClearState(claim);
                        complete = false;
                        return;
                    }
                    foreach (var item in restore) names.Add(ItemsFor(p).ByHash(item.TypeHash)?.Name);
                }
                if (carried.Count > 0)
                {
                    foreach (var (row, held) in carried)
                    {
                        var next = items.Change(row, held.Id, item => item.Reservation == held.Item.Reservation
                            ? item.WithStolen(false) : throw new InvalidOperationException("Heist reservation changed during extraction"));
                        secured.Add((row, next ?? throw new InvalidOperationException("Heist reservation disappeared during extraction")));
                        names.Add(ItemsFor(p).ByHash(held.Item.TypeHash)?.Name);
                    }
                }
                progress = HeistProgress.Update(p, data => Grant(p, plan, data, gains));
            });
            if (progress is null) continue;
            try
            {
                // OnPlayerEntered has reset the alert gauge at the gate. Only a
                // committed extraction produces the summary, even when all jobs capped.
                await PlayerOf(p).Send(InstanceHeist.JobExperienceSummary(gains), "0x0277 Heist job experience");
                if (change is not null)
                    await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(Bag), items.NextRevision(Bag),
                        change.RemovedIds, change.AddedItems), $"Heist extracted wing {plan.WingIndex}: {string.Join(", ", names)}");
                foreach (var row in secured.GroupBy(c => c.Row))
                    await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row.Key), items.NextRevision(row.Key),
                        [.. row.Select(c => c.Item.Id)], [.. row.Select(c => c.Item)]),
                        $"Heist extracted wing {plan.WingIndex}: {string.Join(", ", names)}");
            }
            finally
            {
                // Paid is durable. A failed inventory update cannot postpone the quest to a retry.
                if (owner && plan.Quest is not null) await HeistQuest.Complete(p, plan);
            }
            await HeistProgress.SendState(p, progress, "Heist wing complete");
            await HeistContractTracker.Refresh(p, plan);
            if (!p.Closed && !p.LeavingArea && p.Instance == instance) await ExitConversation(p, plan);
        }
        return complete;
    }

    // The world handler drops the whole conversation if any participant is absent.
    // Match the speakers in audio order, including repeated turns by the same NPC.
    internal static ushort? ExitRow(byte rogue)
    {
        var npcs = ClientTables.Table("NPCs");
        var audio = ClientTables.Table("NPCTextAudio");
        if (npcs.First("Id", HeistStock.Adiyah) is not { } driver
            || ClientTables.Table("HeistNPCs").Row(rogue)?.IntOrNull("Ally_NPCsKey") is not int ally) return null;
        foreach (var row in ClientTables.Table("NPCConversations"))
        {
            if (row.Text("Id")?.EndsWith("AdiyahExit2", StringComparison.Ordinal) != true) continue;
            var speakers = row.Ints("NPCTextAudioKeys").SelectMany(key => audio[key].Ints("NPCs")).Distinct();
            if (speakers.SequenceEqual([driver.Index, ally])) return checked((ushort)row.Index);
        }
        return null;
    }

    static async Task ExitConversation(Player p, HeistContractPlan plan)
    {
        uint driver = HeistWingGuards.DriverId(p);
        if (driver == 0) return;
        foreach (byte hired in plan.Wing.Crew)
        {
            uint id = HeistWingGuards.CompanionId(p, plan, hired);
            if (id == 0 || !p.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead
                || ally.Variety?.Row != ClientTables.Table("HeistNPCs")[hired].Int("MonsterVarietiesKey")
                || ExitRow(hired) is not ushort conversation) continue;
            await PlayerOf(p).Send(InstanceNpcs.Conversation(0, [driver, id], conversation, trailing: 2, orderKey: 0xfffffffe),
                "0x01c8 Heist exit conversation");
            return;
        }
    }
}

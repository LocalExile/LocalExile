using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    const string Arena = "UltimatumArenaEndgame";
    const string TrialKey = "Ultimatum/Inscription";
    const byte SacrificeSlot = 66; // Inventories.UltimatumCraftingItem, manager 0 at 0x140693cf0

    static void OpenTrial(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { Area.Id: Arena } opening) return;
        // The map device will consume the item immediately after resolving this recipe. Refuse an
        // unsupported challenge before payment, even if a catalog lookup below fails.
        request.Opening = null;
        request.Reason = "This Inscribed Ultimatum does not contain a playable challenge.";
        var p = request.Player;
        if (request.Slots is not [{ SourceItem: { UltimatumTrial: { } trial } source }]
            || ItemsFor(p).ByHash(source.TypeHash)?.Id != UltimatumTables.ItemisedTrial
            || Npcs.Find(UltimatumTables.Trialmaster) is not { Supported: true }
            || UltimatumTables.Monsters.Count == 0 || !ObjectivesSupported()
            || ValidateTrial(p, trial) is not { } reward) return;

        // TrialMods are map stats. Add them once to the run so ordinary monster scaling applies
        // to guards and all their replacements, including those summoned during the trial.
        var stats = new Dictionary<uint, int>();
        foreach (int key in reward.Ints("TrialMods"))
        {
            if (ItemsFor(p).Mods.Row(key) is not { } mod) return;
            foreach (var stat in mod.Stats)
            {
                if (stat.Min != stat.Max) return;
                stats[stat.Id] = stats.GetValueOrDefault(stat.Id) + stat.Min;
            }
        }
        var data = new Dictionary<string, string>(opening.ContentData ?? new Dictionary<string, string>())
            { [TrialKey] = JsonSerializer.Serialize(trial) };
        request.Opening = opening with
        {
            Area = opening.Area with { Level = trial.AreaLevel, UsesAtlas = false },
            Mods = opening.Mods.WithFragmentStats(stats), ContentData = data,
        };
        request.Reason = "";
    }

    static ClientRow? ValidateTrial(Player p, UltimatumTrialData trial)
    {
        if (trial.AreaLevel is < 1 or > 100 || trial.Modifiers.Count is < 1 or > 13
            || trial.Modifiers.Distinct().Count() != trial.Modifiers.Count
            || UltimatumTables.Encounters.FirstOrDefault(e => e.Hash == trial.Encounter) is not { } encounter
            || !UltimatumTables.Supported(encounter)) return null;
        var choices = UltimatumTables.EligibleChoices(encounter.Row, faridun: true).ToDictionary(m => m.Hash);
        foreach (ushort hash in trial.Modifiers)
        {
            if (!choices.TryGetValue(hash, out var choice)) return null;
            for (var tier = choice; tier.Previous is int prev; tier = UltimatumTables.Modifiers[prev])
                if (trial.Modifiers.Contains(UltimatumTables.Modifiers[prev].Hash)) return null;
        }
        var reward = TrialReward(trial);
        if (reward is not { } row || row.Text("Id")!.StartsWith("HardMode", StringComparison.Ordinal) != LeagueFor(p).HardMode)
            return null;
        if (trial.RewardType == 4)
        {
            var catalog = UniquesFor(p);
            if (trial.Sacrifice == trial.Result || NamedUnique(catalog, trial.Sacrifice) is null
                || NamedUnique(catalog, trial.Result) is not { } target
                || catalog.Create(target, new Random(0)) is null) return null;
        }
        else if (trial.RewardType != 3 && RequiredStack(p, trial, row) is null) return null;
        return row;
    }

    static ClientRow? TrialReward(UltimatumTrialData trial)
    {
        foreach (var row in ClientTables.Table("UltimatumItemisedRewards"))
            if (row.Int("HASH16") == trial.Reward && row.Int("RewardType") == trial.RewardType) return row;
        return null;
    }

    static UniqueCatalog.Definition? NamedUnique(UniqueCatalog catalog, uint word) =>
        catalog.All.FirstOrDefault(u => catalog.NameWord(u) == word);

    static (uint Type, int Count)? RequiredStack(Player player, UltimatumTrialData trial, ClientRow row)
    {
        var catalog = ItemsFor(player);
        if (trial.RewardType == 1 && row.IntOrNull("SacrificeItem") is int key
            && catalog.Row(key) is { Supported: true } currency && row.Int("SacrificeAmount") is > 0 and var count
            && count <= currency.MaxStack) return (currency.Hash, count);
        // The requirement formatter at 0x1423fdfd0 uses CurrencyItems.StackSize rounded up to half a set.
        if (trial.RewardType == 2 && catalog.ByHash(trial.Sacrifice) is { Supported: true, Class: "DivinationCard" } card)
            return (card.Hash, (card.MaxStack + 1) / 2);
        return null;
    }

    static UltimatumTrialData? Inscription(Player p)
    {
        if (p.Layout.Id != Arena || MapRunOf(p)?.ContentData?.GetValueOrDefault(TrialKey) is not { } json) return null;
        return JsonSerializer.Deserialize<UltimatumTrialData>(json);
    }

    // 0x141ecdad0 → 0x141eccca0. Flag 1 installs the fixed challenge in the area before the
    // native UI binds. The first two bytes have no known effect here. The rest matches the
    // UltimatumTrial component after its area level, including the type-specific hashes.
    static AreaHeader? TrialHeader(Player p)
    {
        if (Inscription(p) is not { } trial) return null;
        var component = new BlobWriter();
        trial.Write(component);
        return new AreaHeader([2, 0, 0, 0, .. component.ToArray().AsSpan(1)], null);
    }

    static Live? PlaceTrial(Player p, UltimatumTrialData trial)
    {
        if (MapOwnerOf(p) is not { } owner || ItemsFor(p).Find(UltimatumTables.ItemisedTrial) is not { } type
            || UltimatumTables.Encounters.FirstOrDefault(e => e.Hash == trial.Encounter) is not { } encounter) return null;
        var altar = p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == AltarType);
        var at = altar is null ? p.Layout.Anchor : (altar.X, altar.Y);
        var run = new UltimatumRun(AreaPopulation.PopulationSeed(p.Layout.Hash, p.Seed), limit: 1);
        var item = ItemCatalog.Create(type) with { ItemLevel = trial.AreaLevel, UltimatumTrial = trial };
        return new(new(owner, at.X, at.Y, trial.AreaLevel, encounter.Row, 0, CharacterSaves.ToSaved(item),
            run.Save(), Inscribed: true), run);
    }

    static bool Matches(Player p, UltimatumTrialData trial, Item item)
    {
        if (item.Sockets.Any(s => s.Gem is not null) || item.SkinTransferSource is not null
            || item.Stolen || item.MercenaryLocked || item.Reservation is not null) return false;
        if (trial.RewardType == 3) return item.Rarity == ItemRarity.Rare && RollsFor(p).Mirror(item) is not null;
        if (trial.RewardType == 4)
        {
            var catalog = UniquesFor(p);
            return catalog.DefinitionOf(item) is { } unique && catalog.NameWord(unique) == trial.Sacrifice;
        }
        return TrialReward(trial) is { } row && RequiredStack(p, trial, row) is { } expected
            && item.TypeHash == expected.Type && item.StackSize == expected.Count;
    }

    string? CheckSacrifice(InventoryPlacement placement)
    {
        if (placement.Row != SacrificeSlot) return null;
        var p = placement.Player;
        if (Of(p) is not { Inscription: { } trial, Run.Current: UltimatumRun.Stage.Waiting } live || !Owner(p, live))
            return "Only the owner of a waiting Inscribed Ultimatum can place a sacrifice.";
        if (ItemsOf(p).Items(SacrificeSlot).Any(i => i.Id != placement.Replaced?.Id))
            return "Remove the previous sacrifice first.";
        return Matches(p, trial, placement.Item) ? null : "Place exactly the required sacrifice, with all gems removed.";
    }

    // The row-66 branch of 0x14030e970 sends 0x0102 (0x14216f210). Ctrl-click may
    // split a larger stack, but confirmation always consumes a single exact stake.
    async Task<bool> MoveStake(Player p, byte[] message)
    {
        if (message.Length != InstanceItems.LeagueWindowMoveLength || message[6] > 1 || message[7] > 1
            || p.Closed || p.LeavingArea || p.PlayerLife == 0 || p.Trade is not null || Volatile.Read(ref p.Sale) is not null
            || Of(p) is not { Inscription: { } trial, Run.Current: UltimatumRun.Stage.Waiting } live || !Owner(p, live))
            return true;
        var move = InstanceItems.ReadLeagueWindowMove(message);
        var items = ItemsOf(p);
        byte from = !move.Into ? SacrificeSlot : move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory;
        InventoryItem? left = null;
        var transfer = Saves.Atomically<ItemMoves.BenchMove?>(() =>
        {
            if (items.Items(from).FirstOrDefault(i => i.Id == move.ItemId) is not { } slot || items.IsOffered(slot.Id))
                return null;
            if (move.Into)
            {
                if (items.Items(SacrificeSlot).Count != 0) return null;
                var stake = slot.Item;
                if (TrialReward(trial) is { } row && RequiredStack(p, trial, row) is { } required
                    && stake.StackSize > required.Count)
                    stake = stake with { StackSize = (ushort)required.Count };
                if (!Matches(p, trial, stake)) return null;
                if (slot.Item.StackSize > stake.StackSize)
                {
                    left = items.SetStackSize(from, slot.Id, slot.Item.StackSize - stake.StackSize);
                    return left is null ? null : new(from, SacrificeSlot, items.Add(SacrificeSlot, 0, 0, stake));
                }
            }
            return ItemMoves.MoveToSlot(items, SacrificeSlot, slot.Id, move.Into, ShapeOf);
        });
        if (transfer is not null)
        {
            var channel = PlayerOf(p);
            await channel.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(from),
                items.NextRevision(from), [move.ItemId], left is null ? [] : [left]));
            await channel.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(transfer.To),
                items.NextRevision(transfer.To), [], [transfer.Placed]));
        }
        return true;
    }

    static Item[]? Prize(Player p, UltimatumTrialData trial, Item stake, Random rng)
    {
        if (!Matches(p, trial, stake)) return null;
        if (trial.RewardType == 3)
            return RollsFor(p).Mirror(stake) is { } copy ? [stake, copy] : null;
        if (trial.RewardType == 4)
        {
            var catalog = UniquesFor(p);
            return NamedUnique(catalog, trial.Result) is { } target && catalog.Create(target, rng) is { } reward
                ? [reward with { ItemLevel = trial.AreaLevel }] : null;
        }
        // Two legal stacks, even for a full currency stack or an odd-sized card set.
        return [stake, stake];
    }

    // The unconfirmed stake belongs to the player. The bag and cursor can both be full
    // on disconnect. Leave it in its saved slot then, and retry outside the arena.
    static void ReturnStake(Player p)
    {
        var items = ItemsOf(p);
        var prefStake = items.Items(SacrificeSlot).FirstOrDefault();
        if (prefStake is null || ShapeOf(prefStake.Item) is null) return;
        var prefLimits = PlayerInventories.ResolveStackLimits(prefStake.Item, ShapeOf);
        Saves.Atomically(() =>
        {
            if (items.Items(SacrificeSlot) is not [var stake] || stake.Item.StackSize == 0 || ShapeOf(stake.Item) is null
                || stake.Item.TypeHash != prefStake.Item.TypeHash
                || stake.Item.Components.Contains("Stack") != prefStake.Item.Components.Contains("Stack")
                || items.Remove(SacrificeSlot, stake.Id) is not { } removed) return;
            // A split currency stack can fit back into its source even without a free cell.
            if (items.TryReceive([removed.Item], ShapeOf, [prefLimits]) is not null) return;
            if (items.Items(PlayerInventories.Cursor).Count == 0)
                items.Put(PlayerInventories.Cursor, removed with { X = 0, Y = 0 });
            else items.Put(SacrificeSlot, removed);
        });
    }

    // Never displace a live cursor, interrupt a trade or retract a new trial's sacrifice.
    static async Task RecoverStake(Player p)
    {
        if (p.Layout.Id == Arena || p.Closed || p.LeavingArea || p.Trade is not null || Volatile.Read(ref p.Sale) is not null) return;
        var items = ItemsOf(p);
        if (items.Items(SacrificeSlot) is not [var stake] || items.Items(PlayerInventories.Cursor).Count != 0
            || ItemMoves.MoveToSlot(items, SacrificeSlot, stake.Id, false, ShapeOf) is not { } moved) return;
        var channel = PlayerOf(p);
        await channel.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(SacrificeSlot),
            items.NextRevision(SacrificeSlot), [stake.Id], []));
        await channel.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.To),
            items.NextRevision(moved.To), [], [moved.Placed]));
    }

    // The native fixed challenge sends 0x016b(0, true) directly (3.29.3d 0x1417609e0).
    // Only the opener stakes an item. Players already inside share the fight, never the payout.
    async Task AcceptTrial(Player p, Live live, UltimatumTrialData trial, InstanceUltimatum.Choice choice)
    {
        if (choice is not { Index: 0, Confirmed: true } || !Owner(p, live)
            || live.Run.Current != UltimatumRun.Stage.Waiting || p.Trade is not null || Volatile.Read(ref p.Sale) is not null
            || Distance(p.Walk.Position(AreaTime(p)), (live.X, live.Y)) > Radius(p, live)) return;
        var items = ItemsOf(p);
        var paid = Saves.Atomically<(uint Id, CharacterSaves.SavedItem[] Prizes)?>(() =>
        {
            if (items.Items(SacrificeSlot) is not [var slot] || items.IsOffered(slot.Id)
                || Prize(p, trial, slot.Item, AreaRng(p)) is not { } prizes) return null;
            var saved = prizes.Select(item => CharacterSaves.ToSaved(item)).ToArray();
            if (items.Remove(SacrificeSlot, slot.Id) is null) return null;
            return (slot.Id, saved);
        });
        if (paid is not { } wager)
        {
            await PlayerOf(p).Send(InstanceChat.ChatLine("Place the required sacrifice in the Trialmaster's window."));
            return;
        }

        // Commit the state before sending anything. No choice, withdrawal or reconnect can pay
        // again. The bank is inaccessible during combat and is discarded on a failed challenge.
        lock (live.Checkpoint)
        {
            live.Run.BeginInscription(trial.Modifiers);
            live.Party.Join(live.Owner, live.Preview, wager.Prizes);
            foreach (var peer in Clients(p).Where(peer => peer != p && peer.PlayerLife > 0))
                live.Party.Join(CharacterName(peer), live.Preview);
        }
        Keep(p, live);
        await CloseMapEntrances(p);
        try
        {
            await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(SacrificeSlot),
                items.NextRevision(SacrificeSlot), [wager.Id], []));
        }
        catch (Exception e) when (IsOutputFailure(p, e)) { await EndFight(p, live); return; }
        await StartWave(p, live);
        await Publish(p, live);
    }
}

using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Betrayal.BetrayalBoard;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

/// <summary>The choices a defeated mission still owes its owner. The encounter itself lives in Gateway memory, so a
/// restart or an expired map would otherwise lose them after the board turn was already saved. Jun redeems them in
/// a town or hideout, apart from any map opened since.</summary>
internal static class BetrayalReceipts
{
    const string SaveKey = "Betrayal.receipts.v1", EpochKey = "betrayal_receipt_epoch", HostedKey = "betrayal_hosted_v1";
    const string SettledKey = "Betrayal.settled";
    /// <summary>Instance ContentState: the receipt this live encounter still answers for.</summary>
    public const string TokenKey = "Betrayal.receipt";
    const int Kept = 8, MaxHosted = 512;
    const long MarkerMs = 24 * 60 * 60 * 1000L;
    const long MaxReceiptAgeMs = 30L * 24 * 60 * 60 * 1000L;

    static readonly uint[] KeptStats =
    [
        Stat.MapBetrayalNonInterrogateOptionsGrantXIntelligence, Stat.MapBetrayalIntelligencePlusPct,
        Stat.MapBetrayalInterrogatedTargetsPctChanceToNotLoseRankOnRelease,
        Stat.MapBetrayalExecutedTargetsGainAnAdditionalRankChancePct, Stat.MapBetrayalExecutedTargetsGrantBonusIntelligence,
        Stat.MapBetrayalItemRewardOptionChancePlusPct, Stat.MapBetrayalItemRewardsDropXAdditionalTimes,
        Stat.MapBetrayalPctChanceVeiledItemsToDropWithFracturedVeiledMod,
    ];

    /// <summary>Bargain item drops committed to the board but not yet placed on the ground.</summary>
    public sealed record PendingDrop(int Row, BetrayalRun.Due Reward, int Count, int Level, int Fractured);

    /// <summary>Rows are the members still to decide. Drops are owed bargain items not yet placed on the ground.
    /// When both are empty the mission credit is still due; once settled the receipt is removed.</summary>
    public sealed record Receipt(string Id, string Epoch, Guid Character, string? League, ulong Instance, long Created,
        string Area, bool Map, int Level, Job Job, int[] Rows, uint Seed, Dictionary<uint, int> Stats, Job[] Counted,
        long At, PendingDrop[]? Drops = null);

    sealed record HostedArea(ulong Instance, long Created, string Area, long At);

    // Stored in the hub instance's ContentState (like BetrayalEncounter.OfferKey) so an on-screen choice
    // survives a module hot-reload and holds no module static references.
    sealed record Recovery(string Id, Guid Character, Offer Offer);
    static string RecoveryKey(Player player) => "Betrayal.recovery." + player.Id;

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static bool Expired(long at, long now, long maxAgeMs) => at <= 0 || at > now + MarkerMs || now - at > maxAgeMs;

    // Receipts are only valid in the save database that issued them. A character file that was
    // imported, copied or edited elsewhere cannot carry one in.
    static string Epoch()
    {
        if (Saves.Db.GetMeta(EpochKey) is { Length: > 0 } known) return known;
        return Saves.Atomically(() =>
        {
            if (Saves.Db.GetMeta(EpochKey) is { Length: > 0 } raced) return raced;
            string made = Guid.NewGuid().ToString("N");
            Saves.Db.SetMeta(EpochKey, made);
            return made;
        });
    }

    static PendingDrop[] CleanDrops(PendingDrop[]? drops) => drops is null ? []
        : [.. drops
            .Where(d => d is { Count: > 0, Count: <= 22, Level: >= 1, Level: <= 100 }
                && d.Reward is BetrayalRun.Due.Reward or BetrayalRun.Due.Unique or BetrayalRun.Due.Currency
                    or BetrayalRun.Due.Map or BetrayalRun.Due.Scarabs)
            .Select(d => d with { Fractured = Math.Clamp(d.Fractured, 0, 100) })];

    static List<Receipt> Read(string? text, string epoch)
    {
        if (text == null) return [];
        try
        {
            return [.. (JsonSerializer.Deserialize<List<Receipt>>(text) ?? [])
                .Where(r => r is { Id.Length: > 0, Area: not null, Rows: not null, Stats: not null, Counted: not null, At: > 0 }
                    && r.Epoch == epoch && r.Job is >= Job.Fortification and <= Job.Research)
                .Select(r => r with { Level = Math.Clamp(r.Level, 1, 100), Drops = CleanDrops(r.Drops) })];
        }
        catch (JsonException) { return []; }
    }

    static List<Receipt> Load(string owner, string epoch) => Read(CharacterSaves.ModuleData(owner, SaveKey), epoch);

    static bool Change(string owner, string? league, string epoch, Func<List<Receipt>, bool> apply, bool pruneOtherLeague = true) =>
        CharacterSaves.ChangeModuleData(owner, SaveKey, old =>
        {
            var list = Read(old, epoch);
            if (!apply(list)) return null;
            long now = Now;
            list.RemoveAll(r => !Held(r.Id) && (Expired(r.At, now, MaxReceiptAgeMs)
                || (pruneOtherLeague && !SameLeague(r.League, league) && Expired(r.At, now, MarkerMs))));
            while (list.Count > Kept)
            {
                // Age out unredeemable other-league receipts first, then the oldest unheld one; never evict a live instance.
                int at = pruneOtherLeague ? list.FindIndex(r => !Held(r.Id) && !SameLeague(r.League, league)) : -1;
                if (at < 0) at = list.FindIndex(r => !Held(r.Id));
                if (at < 0) break;
                var dropped = list[at];
                list.RemoveAt(at);
                Console.WriteLine($"[betrayal] receipt {dropped.Id} ({dropped.Area}, {dropped.Rows.Length} row(s), {dropped.Drops?.Length ?? 0} drop(s)) evicted (cap {Kept})");
            }
            return JsonSerializer.Serialize(list);
        });

    static bool Replace(List<Receipt> list, string id, Func<Receipt, Receipt?> change)
    {
        int at = list.FindIndex(r => r.Id == id);
        if (at < 0) return false;
        if (change(list[at]) is not { } next) return false;
        list[at] = next;
        return true;
    }

    static List<HostedArea> ReadHosted()
    {
        if (Saves.Db.GetMeta(HostedKey) is not { Length: > 0 } raw) return [];
        try
        {
            return [.. (JsonSerializer.Deserialize<List<HostedArea>>(raw) ?? [])
                .Where(h => h is { Instance: not 0, Created: not 0, Area.Length: > 0, At: > 0 })];
        }
        catch (JsonException) { return []; }
    }

    // Stored in the save database's meta table so any entrant (owner or guest, map or campaign) sees
    // that a retained instance already ran its mission after a Gateway restart, independent of the receipt cap.
    public static void MarkHosted(Player player)
    {
        if (player.InstanceNumber == 0 || player.InstanceCreated == 0) return;
        Saves.Atomically(() =>
        {
            long now = Now;
            var list = ReadHosted();
            list.RemoveAll(h => Expired(h.At, now, MarkerMs)
                || (h.Instance == player.InstanceNumber && h.Created == player.InstanceCreated && h.Area == player.Layout.Id));
            list.Add(new(player.InstanceNumber, player.InstanceCreated, player.Layout.Id, now));
            if (list.Count > MaxHosted) list.RemoveRange(0, list.Count - MaxHosted);
            Saves.Db.SetMeta(HostedKey, JsonSerializer.Serialize(list));
        });
    }

    static bool Held(string id) => Program.Instances.Snapshot().Any(s =>
        s.ContentState.TryGetValue(TokenKey, out string? token) && token == id);

    static bool SameLeague(string? a, string? b) =>
        string.Equals(AccountStash.Key("", a), AccountStash.Key("", b), StringComparison.OrdinalIgnoreCase);

    static void Flush(Player player) => Flush(CharacterName(player), player);

    static void Flush(string owner, Player? online) =>
        Saves.FlushSession(owner, online?.Character.Account, online?.Character.League);

    static string InstanceOwnerName(Player player) =>
        MapRunOf(player)?.Owner ?? player.Instance.ContentState.GetValueOrDefault("Betrayal.owner") ?? CharacterName(player);

    static Player? OnlineCharacter(Player hint, string name) =>
        string.Equals(CharacterName(hint), name, StringComparison.OrdinalIgnoreCase) ? hint
        : InGame.Keys.FirstOrDefault(p => !p.Closed && string.Equals(CharacterName(p), name, StringComparison.OrdinalIgnoreCase));

    static Job[] CountedIn(Player owner) => [.. Enum.GetValues<Job>()
        .Where(job => owner.Instance.ContentState.ContainsKey($"Betrayal.progress.{job}"))];

    /// <summary>The board turn of this instance was just saved: mark the instance hosted and note who still kneels.
    /// Call inside the same save transaction as the turn.</summary>
    public static void Record(Player owner, int level, Job job, int[] rows)
    {
        MarkHosted(owner);
        var state = owner.Instance.ContentState;
        if (state.ContainsKey(TokenKey) || rows.Length == 0 || owner.Character.Id is not { } character) return;
        string epoch = Epoch();
        string id = Guid.NewGuid().ToString("N");
        var mods = MapModsOf(owner);
        var receipt = new Receipt(id, epoch, character, owner.Character.League, owner.InstanceNumber,
            owner.InstanceCreated, owner.Layout.Id, MapRunOf(owner) != null, level, job, rows, owner.Seed,
            KeptStats.ToDictionary(s => s, s => mods?.Get(s) ?? 0), CountedIn(owner), Now, []);
        state[TokenKey] = id;
        Saves.Db.OnRollback(() => state.TryRemove(new KeyValuePair<string, string>(TokenKey, id)));
        bool added = Change(CharacterName(owner), owner.Character.League, epoch, list =>
        {
            if (owner.InstanceNumber != 0 && owner.InstanceCreated != 0
                && list.Any(r => r.Instance == owner.InstanceNumber && r.Created == owner.InstanceCreated && r.Area == owner.Layout.Id))
                return false;
            list.Add(receipt);
            return true;
        });
        if (!added) state.TryRemove(new KeyValuePair<string, string>(TokenKey, id));
    }

    /// <summary>A member of the live encounter was decided or retired. Call inside the choice's save transaction.</summary>
    public static void Commit(Player owner, params int[] rows) => Commit(owner, null, rows);

    /// <summary>A member of the live encounter was decided (optionally queueing owed bargain drops). Call inside the choice's save transaction.</summary>
    public static void Commit(Player owner, PendingDrop? drop, params int[] rows)
    {
        if (!owner.Instance.ContentState.TryGetValue(TokenKey, out string? id)) return;
        string epoch = Epoch();
        var counted = CountedIn(owner);
        Change(CharacterName(owner), owner.Character.League, epoch, list => Replace(list, id, r =>
        {
            int[] left = [.. r.Rows.Except(rows)];
            PendingDrop[] drops = drop is null ? (r.Drops ?? []) : [.. (r.Drops ?? []), drop];
            // Keep the empty receipt until CompleteChoices writes mission credit (Settled), so a crash in between still settles at Jun.
            return r with { Rows = left, Counted = counted, Drops = drops, At = Now };
        }));
    }

    /// <summary>A queued live-map bargain item was rolled and placed on the ground.</summary>
    public static void DropDelivered(Player player, int row, BetrayalRun.Due reward)
    {
        if (player.Instance?.ContentState is not { } state || !state.TryGetValue(TokenKey, out string? id)) return;
        string owner = InstanceOwnerName(player);
        var online = OnlineCharacter(player, owner);
        string epoch = Epoch();
        Saves.Atomically(() =>
        {
            bool changed = Change(owner, online?.Character.League, epoch, list =>
            {
                int at = list.FindIndex(r => r.Id == id);
                if (at < 0 || list[at].Drops is not { Length: > 0 } drops) return false;
                int idx = Array.FindIndex(drops, d => d.Row == row && d.Reward == reward);
                if (idx < 0) return false;
                var next = drops.ToList();
                if (next[idx].Count > 1) next[idx] = next[idx] with { Count = next[idx].Count - 1 };
                else next.RemoveAt(idx);
                var r = list[at];
                if (r.Rows.Length == 0 && next.Count == 0 && state.ContainsKey(SettledKey)) list.RemoveAt(at);
                else list[at] = r with { Drops = [.. next], At = Now };
                return true;
            }, pruneOtherLeague: online != null);
            if (changed) Flush(owner, online);
        });
    }

    /// <summary>The live map's mission credit has been written: remove the receipt once no rows or drops remain.</summary>
    public static void Settled(Player owner)
    {
        if (owner.Instance?.ContentState is not { } state || !state.TryGetValue(TokenKey, out string? id)) return;
        state[SettledKey] = "1";
        string epoch = Epoch();
        Saves.Atomically(() =>
        {
            if (Change(CharacterName(owner), owner.Character.League, epoch,
                list => list.RemoveAll(r => r.Id == id && r.Rows.Length == 0 && (r.Drops?.Length ?? 0) == 0) > 0))
                Flush(owner);
        });
    }

    /// <summary>The live mission failed: mark the instance hosted when requested and remove any written receipt so Jun
    /// does not offer it later. The hosted marker stays so a retained instance does not host a second mission.</summary>
    public static void Fail(Player player, bool markHosted = false)
    {
        if (markHosted) MarkHosted(player);
        if (player.Instance?.ContentState is not { } state || !state.TryGetValue(TokenKey, out string? id)) return;
        string owner = InstanceOwnerName(player);
        var online = OnlineCharacter(player, owner);
        string epoch = Epoch();
        Saves.Atomically(() =>
        {
            if (Change(owner, online?.Character.League, epoch, list => list.RemoveAll(r => r.Id == id) > 0, pruneOtherLeague: online != null))
                Flush(owner, online);
        });
        state.TryRemove(new KeyValuePair<string, string>(TokenKey, id));
    }

    public static void Saved(Player owner) => Flush(owner);

    /// <summary>This instance already had its mission before the Gateway restarted. Do not host it again.</summary>
    public static bool Hosted(Player player) => player.InstanceNumber != 0 && player.InstanceCreated != 0
        && !player.Instance.ContentState.ContainsKey(TokenKey)
        && ReadHosted().Any(h => h.Instance == player.InstanceNumber && h.Created == player.InstanceCreated
            && h.Area == player.Layout.Id && !Expired(h.At, Now, MarkerMs));

    // No Auth lookup: the live encounter holds the token for as long as this Gateway can still offer
    // the choices in the map. Once no instance holds it, only Jun can.
    static IEnumerable<Receipt> Redeemable(Player player, string epoch) => player.Character.Id is not { } character ? []
        : Load(CharacterName(player), epoch).Where(r => r.Character == character
            && SameLeague(r.League, player.Character.League) && !Held(r.Id));

    public static void Forget(Player player) => player.Instance?.ContentState.TryRemove(RecoveryKey(player), out _);

    static Task Tell(Player player, string text) => Send(player, InstanceChat.ChatLine(text), $"0x0017 betrayal: {text}");

    static bool Ready(Player player, InstanceState instance) =>
        !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !HardcoreProgressBlocked(player)
        && ReferenceEquals(player.Instance, instance) && Investigation.InTownOrHideout(player);

    // Drop any owed bargain items for one receipt: roll first, clear+flush atomically, then add privately to ground.
    static async Task<bool> DeliverDrops(Player player, InstanceState instance, string receiptId, string epoch)
    {
        if (!Ready(player, instance)) return false;
        if (!GameEvents.AllowsLoot(player))
        {
            await Tell(player, "Items cannot drop here. Speak to Jun again somewhere they can.");
            return false;
        }
        string owner = CharacterName(player);
        var receipt = Redeemable(player, epoch).FirstOrDefault(r => r.Id == receiptId);
        if (receipt is not { Drops.Length: > 0 }) return true;
        foreach (var drop in receipt.Drops)
        {
            if (!Ready(player, instance)) return false;
            var member = Targets.FirstOrDefault(m => m.Row == drop.Row);
            List<Item>? rolled = member != null
                ? BetrayalRewards.RollRecovered(player, member, drop.Level, drop.Count, drop.Reward, drop.Fractured)
                : null;
            if (member == null)
                Console.WriteLine($"[betrayal] unknown recovered member {drop.Row}; dropping owed reward");
            bool cleared = Saves.Atomically(() =>
            {
                if (!Change(owner, player.Character.League, epoch, list => Replace(list, receiptId, r =>
                {
                    if (r.Drops is not { Length: > 0 }) return null;
                    int idx = Array.IndexOf(r.Drops, drop);
                    if (idx < 0) return null;
                    var next = r.Drops.ToList();
                    next.RemoveAt(idx);
                    return r with { Drops = [.. next], At = Now };
                }))) return false;
                Flush(player);
                return true;
            });
            if (!cleared) return false;
            if (member != null && rolled is { Count: > 0 })
            {
                var placed = BetrayalRewards.PlaceRecovered(player, member, rolled);
                if (placed.Count > 0 && Ready(player, instance))
                    await BetrayalRewards.Present(player, placed);
            }
        }
        return true;
    }

    // Finish receipts whose last member and owed drops are done: mission credit, then remove the receipt.
    static async Task<bool> Settle(Player player, InstanceState instance, string epoch)
    {
        string owner = CharacterName(player);
        bool changed = false;
        try
        {
            foreach (var done in Redeemable(player, epoch).Where(r => r.Rows.Length == 0 && (r.Drops?.Length ?? 0) == 0).ToList())
            {
                if (!Ready(player, instance)) return false;
                await Investigation.Mark(player, Investigation.CompletedFlag(done.Job),
                    Investigation.CampaignCredit(done.Area, done.Map, LeagueFor(player).HardMode, done.Job)
                        ? BetrayalEncounter.CampaignCompleteLeagueFlag : null);
                if (!Change(owner, player.Character.League, epoch,
                    list => list.RemoveAll(r => r.Id == done.Id && r.Rows.Length == 0 && (r.Drops?.Length ?? 0) == 0) > 0))
                    return false;
                changed = true;
            }
            return true;
        }
        finally
        {
            if (changed) Flush(player);
        }
    }

    /// <summary>Jun's Investigation in a town or hideout: deliver any leftover bargain items and offer the next member a lost map still owes.</summary>
    public static async Task<bool> Offer(Player player, BetrayalBoard board)
    {
        Forget(player);
        var instance = player.Instance;
        if (!Ready(player, instance)
            || !player.Character.LeagueQuestFlags.Contains(BetrayalEncounter.JunTutorialCompleteLeagueFlag)
            || player.Character.Id is not { } character) return false;
        string owner = CharacterName(player);
        string epoch = Epoch();
        int limit = Math.Max(Kept, Load(owner, epoch).Count) * (BetrayalBoard.Slots + 2) + 8;
        for (int step = 0; step < limit && Ready(player, instance) && Redeemable(player, epoch).FirstOrDefault() is { } receipt; step++)
        {
            if (receipt.Drops is { Length: > 0 })
            {
                if (!GameEvents.AllowsLoot(player))
                {
                    await Tell(player, "Items cannot drop here. Speak to Jun again somewhere they can.");
                    return true;
                }
                if (!await DeliverDrops(player, instance, receipt.Id, epoch) || !Ready(player, instance)) return false;
                board = BetrayalBoard.Load(player);
                continue;
            }
            if (receipt.Rows.Length == 0)
            {
                if (!await Settle(player, instance, epoch) || !Ready(player, instance)) return false;
                board = BetrayalBoard.Load(player);
                continue;
            }
            int row = receipt.Rows[0];
            var offer = board.Propose(row, receipt.Job, receipt.Rows, new Random(unchecked((int)receipt.Seed ^ row * 7919)),
                receipt.Level, receipt.Stats.GetValueOrDefault(Stat.MapBetrayalItemRewardOptionChancePlusPct));
            if (offer == null)
            {
                // Imprisoned or replaced since. Retire the member without paying, as the map would.
                if (!Change(owner, player.Character.League, epoch, list => Replace(list, receipt.Id,
                    r => r.Rows.Contains(row) ? r with { Rows = [.. r.Rows.Except([row])], At = Now } : null)))
                    return false;
                Flush(player);
                Console.WriteLine($"[betrayal] recovered member {row} is no longer free and leaves without a choice");
                continue;
            }
            if (!Ready(player, instance)) return false;
            instance.ContentState[RecoveryKey(player)] = JsonSerializer.Serialize(new Recovery(receipt.Id, character, offer));
            await Send(player, Investigation.ChoicePacket(offer), $"0x0248 recovered Syndicate member {row} offers {offer.Action}");
            return true;
        }
        return false;
    }

    /// <summary>0x0249 for an offer made by <see cref="Offer"/>. False when none is displayed.</summary>
    public static async Task<bool> Reply(Player player, byte[] bytes)
    {
        string key = RecoveryKey(player);
        var instance = player.Instance;
        if (instance?.ContentState is not { } state || !state.TryGetValue(key, out string? raw)) return false;
        Recovery? pending;
        try { pending = JsonSerializer.Deserialize<Recovery>(raw); }
        catch (JsonException) { state.TryRemove(new KeyValuePair<string, string>(key, raw)); return false; }
        if (pending is not { Id.Length: > 0, Offer: not null } || pending.Character != player.Character.Id)
        {
            state.TryRemove(new KeyValuePair<string, string>(key, raw));
            return false;
        }
        if (Investigation.Reply(bytes, pending.Offer) is not { } choice) return true;
        if (!Ready(player, instance))
        {
            state.TryRemove(new KeyValuePair<string, string>(key, raw));
            return true;
        }
        if (!state.TryRemove(new KeyValuePair<string, string>(key, raw))) return true;
        bool items = choice is >= Choice.UniqueItem and <= Choice.Scarabs;
        if (items && !GameEvents.AllowsLoot(player))
        {
            await Tell(player, "Items cannot drop here. Speak to Jun again somewhere they can.");
            return true;
        }
        string epoch = Epoch();
        string owner = CharacterName(player);
        int row = pending.Offer.Row;
        Receipt? used = null;
        bool saved = Saves.Atomically(() =>
        {
            // Read again inside the transaction: the receipt must still be this character's and unheld.
            if (Redeemable(player, epoch).FirstOrDefault(r => r.Id == pending.Id) is not { Rows.Length: > 0 } receipt
                || receipt.Rows[0] != row) return false;
            var counted = receipt.Counted.ToHashSet();
            if (!RecordProgress(owner, receipt.Level, Job.Unassigned, counted.Add, board => board.Apply(pending.Offer, choice,
                id => receipt.Stats.GetValueOrDefault(id), new Random(unchecked((int)receipt.Seed ^ row * 7919))))) return false;
            int[] gone = choice == Choice.RemoveOther ? [row, pending.Offer.Other] : [row];
            PendingDrop[] drops = receipt.Drops ?? [];
            if (items)
            {
                var (reward, count) = BetrayalEncounter.Bargain(choice, receipt.Stats.GetValueOrDefault(Stat.MapBetrayalItemRewardsDropXAdditionalTimes));
                drops = [.. drops, new PendingDrop(row, reward, count, receipt.Level,
                    Math.Clamp(receipt.Stats.GetValueOrDefault(Stat.MapBetrayalPctChanceVeiledItemsToDropWithFracturedVeiledMod), 0, 100))];
            }
            if (!Change(owner, player.Character.League, epoch, list => Replace(list, receipt.Id,
                r => r with { Rows = [.. r.Rows.Except(gone)], Counted = [.. counted], Drops = drops, At = Now })))
                throw new InvalidOperationException("Betrayal receipt vanished inside its own transaction");
            Flush(player);
            used = receipt;
            return true;
        });
        if (!saved || used == null)
        {
            if (Ready(player, instance))
                await Tell(player, "That Investigation choice is no longer current. Speak to Jun again.");
            return true;
        }
        Console.WriteLine($"[betrayal] 0x0249 recovered member {row} committed {choice}");
        if (items) await DeliverDrops(player, instance, used.Id, epoch);
        if (choice == Choice.Interrogate && used.Job == Job.Fortification && !used.Map
            && !player.Character.LeagueQuestFlags.Contains(BetrayalEncounter.CampaignCompleteLeagueFlag)
            && Ready(player, instance))
            await Investigation.Mark(player, Investigation.FirstFortInterrogated);
        await Settle(player, instance, epoch);
        if (!Ready(player, instance)) return true;
        var board = BetrayalBoard.Load(player);
        await Investigation.Progress(player, board);
        await Investigation.Show(player, board);
        if (!Ready(player, instance)) return true;
        var remaining = Redeemable(player, epoch).ToList();
        int left = remaining.Sum(r => r.Rows.Length);
        if (left > 0) await Tell(player, $"{left} captured Syndicate member{(left == 1 ? " still awaits" : "s still await")} your decision. Speak to Jun again.");
        else if (remaining.Any(r => r.Drops is { Length: > 0 }) && GameEvents.AllowsLoot(player))
            await Tell(player, "Syndicate bargain rewards still await delivery. Speak to Jun again.");
        return true;
    }
}

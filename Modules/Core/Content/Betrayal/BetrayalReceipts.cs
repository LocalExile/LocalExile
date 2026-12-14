using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using static GameServer.Modules.Betrayal.BetrayalBoard;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

/// <summary>The choices a defeated mission still owes its owner. The encounter itself lives in Gateway memory, so a
/// restart or an expired map would otherwise lose them after the board turn was already saved. Jun redeems them in
/// a town or hideout, apart from any map opened since.</summary>
internal static class BetrayalReceipts
{
    const string SaveKey = "Betrayal.receipts.v1", EpochKey = "betrayal_receipt_epoch";
    /// <summary>Instance ContentState: the receipt this live encounter still answers for.</summary>
    public const string TokenKey = "Betrayal.receipt";
    const int Kept = 8;
    const long MarkerMs = 24 * 60 * 60 * 1000L;

    static readonly uint[] KeptStats =
    [
        Stat.MapBetrayalNonInterrogateOptionsGrantXIntelligence, Stat.MapBetrayalIntelligencePlusPct,
        Stat.MapBetrayalInterrogatedTargetsPctChanceToNotLoseRankOnRelease,
        Stat.MapBetrayalExecutedTargetsGainAnAdditionalRankChancePct, Stat.MapBetrayalExecutedTargetsGrantBonusIntelligence,
        Stat.MapBetrayalItemRewardOptionChancePlusPct, Stat.MapBetrayalItemRewardsDropXAdditionalTimes,
        Stat.MapBetrayalPctChanceVeiledItemsToDropWithFracturedVeiledMod,
    ];

    /// <summary>Rows are the members still to decide. Empty and not Spent: the mission credit is still due.
    /// Spent receipts stay for a day so a retained instance does not host its mission again.</summary>
    public sealed record Receipt(string Id, string Epoch, Guid Character, string? League, ulong Instance, long Created,
        string Area, bool Map, int Level, Job Job, int[] Rows, uint Seed, Dictionary<uint, int> Stats, Job[] Counted,
        long At, bool Spent);

    sealed record Recovery(string Id, Offer Offer);
    // Lives with this module assembly: a retired module forgets the offers it displayed.
    static readonly ConditionalWeakTable<Player, Recovery> offers = [];

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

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

    static List<Receipt> Read(string? text, string epoch)
    {
        if (text == null) return [];
        try
        {
            return [.. (JsonSerializer.Deserialize<List<Receipt>>(text) ?? []).Where(r => r is
                { Id.Length: > 0, Area: not null, Rows: not null, Stats: not null, Counted: not null } && r.Epoch == epoch)];
        }
        catch (JsonException) { return []; }
    }

    internal static List<Receipt> Load(string owner) => Read(CharacterSaves.ModuleData(owner, SaveKey), Epoch());

    static bool Change(string owner, Func<List<Receipt>, bool> apply)
    {
        string epoch = Epoch();
        return CharacterSaves.ChangeModuleData(owner, SaveKey, old =>
        {
            var list = Read(old, epoch);
            if (!apply(list)) return null;
            long now = Now;
            list.RemoveAll(r => r.Spent && now - r.At > MarkerMs);
            while (list.Count > Kept) list.RemoveAt(Math.Max(0, list.FindIndex(r => r.Spent)));
            return JsonSerializer.Serialize(list);
        });
    }

    static bool Replace(List<Receipt> list, string id, Func<Receipt, Receipt> change)
    {
        int at = list.FindIndex(r => r.Id == id);
        if (at < 0) return false;
        list[at] = change(list[at]);
        return true;
    }

    static bool Held(string id) => Program.Instances.Snapshot().Any(s =>
        s.ContentState.TryGetValue(TokenKey, out string? token) && token == id);

    static bool SameLeague(string? a, string? b) =>
        string.Equals(AccountStash.Key("", a), AccountStash.Key("", b), StringComparison.OrdinalIgnoreCase);

    static void Flush(Player player) =>
        Saves.FlushSession(CharacterName(player), player.Character.Account, player.Character.League);

    static Job[] CountedIn(Player owner) => [.. Enum.GetValues<Job>()
        .Where(job => owner.Instance.ContentState.ContainsKey($"Betrayal.progress.{job}"))];

    /// <summary>The board turn of this instance was just saved: note who still kneels. Call inside the same
    /// save transaction as the turn.</summary>
    public static void Record(Player owner, int level, Job job, int[] rows)
    {
        if (rows.Length == 0 || owner.Character.Id is not { } character) return;
        var state = owner.Instance.ContentState;
        string id = Guid.NewGuid().ToString("N");
        var mods = MapModsOf(owner);
        var receipt = new Receipt(id, Epoch(), character, owner.Character.League, owner.InstanceNumber,
            owner.InstanceCreated, owner.Layout.Id, MapRunOf(owner) != null, level, job, rows, owner.Seed,
            KeptStats.ToDictionary(s => s, s => mods?.Get(s) ?? 0), CountedIn(owner), Now, false);
        if (!Change(CharacterName(owner), list => { list.Add(receipt); return true; })) return;
        state[TokenKey] = id;
        Saves.Db.OnRollback(() => state.TryRemove(TokenKey, out _));
    }

    /// <summary>A member of the live encounter was decided or retired. Call inside the choice's save transaction.</summary>
    public static void Commit(Player owner, params int[] rows)
    {
        if (!owner.Instance.ContentState.TryGetValue(TokenKey, out string? id)) return;
        var counted = CountedIn(owner);
        Change(CharacterName(owner), list => Replace(list, id, r =>
        {
            int[] left = [.. r.Rows.Except(rows)];
            // The live map pays its own mission credit when the last member leaves.
            return r with { Rows = left, Counted = counted, Spent = left.Length == 0, At = Now };
        }));
    }

    public static void Saved(Player owner) => Flush(owner);

    /// <summary>This instance already had its mission before the Gateway restarted. Do not host it again.</summary>
    public static bool Hosted(string owner, Player player) => player.InstanceCreated != 0
        && !player.Instance.ContentState.ContainsKey(TokenKey)
        && Load(owner).Any(r => r.Instance == player.InstanceNumber && r.Created == player.InstanceCreated
            && r.Area == player.Layout.Id);

    // No Auth lookup: the live encounter holds the token for as long as this Gateway can still offer
    // the choices in the map. Once no instance holds it, only Jun can.
    static IEnumerable<Receipt> Redeemable(Player player) => player.Character.Id is not { } character ? []
        : Load(CharacterName(player)).Where(r => !r.Spent && r.Character == character
            && SameLeague(r.League, player.Character.League) && !Held(r.Id));

    public static void Forget(Player player) => offers.Remove(player);

    // Finish receipts whose last member is decided: mission credit, then the marker.
    static async Task Settle(Player player)
    {
        foreach (var done in Redeemable(player).Where(r => r.Rows.Length == 0).ToList())
        {
            await Investigation.Mark(player, Investigation.CompletedFlag(done.Job),
                Investigation.CampaignCredit(done.Area, done.Map, LeagueFor(player).HardMode, done.Job)
                    ? BetrayalEncounter.CampaignCompleteLeagueFlag : null);
            Change(CharacterName(player), list => Replace(list, done.Id, r => r with { Spent = true, At = Now }));
        }
        Flush(player);
    }

    /// <summary>Jun's Investigation in a town or hideout: offer the next member a lost map still owes.</summary>
    public static async Task<bool> Offer(Player player, BetrayalBoard board)
    {
        offers.Remove(player);
        if (!Investigation.InHub(player)
            || !player.Character.LeagueQuestFlags.Contains(BetrayalEncounter.JunTutorialCompleteLeagueFlag)) return false;
        string owner = CharacterName(player);
        while (Redeemable(player).FirstOrDefault() is { } receipt)
        {
            if (receipt.Rows.Length == 0)
            {
                await Settle(player);
                continue;
            }
            int row = receipt.Rows[0];
            var offer = board.Propose(row, receipt.Job, receipt.Rows, new Random(unchecked((int)receipt.Seed ^ row * 7919)),
                receipt.Level, receipt.Stats.GetValueOrDefault(Stat.MapBetrayalItemRewardOptionChancePlusPct));
            if (offer == null)
            {
                // Imprisoned or replaced since. Retire the member without paying, as the map would.
                if (!Change(owner, list => Replace(list, receipt.Id, r => r with { Rows = r.Rows[1..] }))) return false;
                Console.WriteLine($"[betrayal] recovered member {row} is no longer free and leaves without a choice");
                continue;
            }
            offers.AddOrUpdate(player, new(receipt.Id, offer));
            await Send(player, Investigation.ChoicePacket(offer), $"0x0248 recovered Syndicate member {row} offers {offer.Action}");
            return true;
        }
        return false;
    }

    /// <summary>0x0249 for an offer made by <see cref="Offer"/>. False when none is displayed.</summary>
    public static async Task<bool> Reply(Player player, byte[] bytes)
    {
        if (!offers.TryGetValue(player, out var pending)) return false;
        offers.Remove(player);
        if (Investigation.Reply(bytes, pending.Offer) is not { } choice || !Investigation.InHub(player)
            || player.Closed || player.LeavingArea) return true;
        bool items = choice is >= Choice.UniqueItem and <= Choice.Scarabs;
        if (items && !GameEvents.AllowsLoot(player))
        {
            await PlayerOf(player).Tell("Items cannot drop here. Speak to Jun again somewhere they can.");
            return true;
        }
        string owner = CharacterName(player);
        int row = pending.Offer.Row;
        Receipt? used = null;
        bool saved = Saves.Atomically(() =>
        {
            // Read again inside the transaction: the receipt must still be this character's and unheld.
            if (Redeemable(player).FirstOrDefault(r => r.Id == pending.Id) is not { Rows.Length: > 0 } receipt
                || receipt.Rows[0] != row) return false;
            var counted = receipt.Counted.ToHashSet();
            if (!RecordProgress(owner, receipt.Level, Job.Unassigned, counted.Add, board => board.Apply(pending.Offer, choice,
                id => receipt.Stats.GetValueOrDefault(id), new Random(unchecked((int)receipt.Seed ^ row * 7919))))) return false;
            int[] gone = choice == Choice.RemoveOther ? [row, pending.Offer.Other] : [row];
            if (!Change(owner, list => Replace(list, receipt.Id, r => r with { Rows = [.. r.Rows.Except(gone)], Counted = [.. counted] })))
                throw new InvalidOperationException("Betrayal receipt vanished inside its own transaction");
            used = receipt;
            return true;
        });
        if (!saved || used == null) return true;
        Flush(player);
        Console.WriteLine($"[betrayal] 0x0249 recovered member {row} committed {choice}");
        if (items && Targets.FirstOrDefault(m => m.Row == row) is { } member)
        {
            var (reward, count) = BetrayalEncounter.Bargain(choice, used.Stats.GetValueOrDefault(Stat.MapBetrayalItemRewardsDropXAdditionalTimes));
            await BetrayalRewards.DropRecovered(player, member, used.Level, count, reward,
                used.Stats.GetValueOrDefault(Stat.MapBetrayalPctChanceVeiledItemsToDropWithFracturedVeiledMod));
        }
        await Settle(player);
        await Investigation.Show(player);
        int left = Redeemable(player).Sum(r => r.Rows.Length);
        if (left > 0) await PlayerOf(player).Tell($"{left} captured Syndicate member{(left == 1 ? " still awaits" : "s still await")} your decision. Speak to Jun again.");
        return true;
    }
}

using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;
using G = global::Game;

namespace GameServer.Modules.Settlers.Town;

/// <summary>Direction of a gold transfer between <see cref="AccountStash"/> and Kingsmarch <see cref="VillageTownState.TreasuryGold"/>.</summary>
public enum GoldTransferDirection
{
    Deposit = 1,
    Withdraw = 2,
}

/// <summary>Durable in-flight gold transfer intent stored in <c>village_towns.state_json</c> for two-phase crash recovery.</summary>
public sealed record PendingGoldTransfer(
    long TransferId,
    GoldTransferDirection Direction,
    uint Amount,
    string StashKey);

/// <summary>
/// Crash-consistent gold transfers between pinned <see cref="AccountStash"/> (<c>stash_saves</c>) and
/// <see cref="VillageStore"/> (<c>village_towns.treasury_gold</c>).
/// <para>
/// When both stores share <see cref="Saves.Db"/> (the standard Gateway runtime), transfers execute inside a single
/// <see cref="SaveDatabase.Atomically{T}"/> WAL transaction that flushes the pinned session stash (<see cref="Saves.FlushSession"/>)
/// together with <c>village_towns</c> and rolls back both in-memory caches on failure — preventing pinned-stash gold
/// duplication or loss on crash.
/// </para>
/// <para>
/// When operating across separate <see cref="SaveDatabase"/> instances (or exercising the two-phase recovery ledger),
/// transfers use a durable two-phase journal (<see cref="PendingGoldTransfer"/> in <c>village_towns.state_json</c>)
/// paired with an atomic idempotency receipt (<c>settlers.gold-tx.v1</c>) in <see cref="AccountStash"/> so a crash at
/// ANY point between commits deterministically rolls back or rolls forward with zero gold duplication or loss.
/// </para>
/// </summary>
public static class VillageGoldLedger
{
    internal const string StashReceiptModuleKey = "settlers.gold-tx.v1";
    const int MaxRetainedReceipts = 32;

    public readonly record struct TransferResult(uint ActualAmount, uint PlayerGoldAfter, bool FirstDeposit);

    public static string StashKeyOf(Player player)
    {
        string account = string.IsNullOrEmpty(player.Character.Account)
            ? Program.CharacterName(player)
            : player.Character.Account;
        return AccountStash.Key(account, player.Character.League);
    }

    /// <summary>
    /// Deterministically reconciles any in-flight <see cref="VillageTownState.PendingGoldTransfer"/> against
    /// <paramref name="stash"/>'s durable receipt log. Idempotent across repeated calls and crash retries.
    /// Caller must hold <see cref="VillageTownState.Gate"/>.
    /// </summary>
    public static bool ReconcilePendingLocked(VillageTownState state, AccountStash stash, SaveDatabase? db = null)
    {
        if (state.PendingGoldTransfer is not { } pending) return false;
        bool appliedInStash = HasStashReceipt(stash, pending.TransferId);

        if (pending.Direction == GoldTransferDirection.Deposit)
        {
            // Phase 1 prepared intent without crediting treasury; Phase 2 debited stash + wrote receipt.
            // If Phase 2 committed, roll forward by crediting treasury; otherwise roll back by clearing intent.
            if (appliedInStash)
            {
                state.TreasuryGold = SaturatingAdd(state.TreasuryGold, pending.Amount);
                if (pending.Amount > 0)
                    state.TutorialFlags |= VillageTutorialFlags.FirstGoldDeposited;
            }
        }
        else if (pending.Direction == GoldTransferDirection.Withdraw)
        {
            // Phase 1 reserved/debited treasury + wrote intent; Phase 2 credited stash + wrote receipt.
            // If Phase 2 committed, finalize by clearing intent; otherwise roll back by restoring treasury.
            if (!appliedInStash)
                state.TreasuryGold = SaturatingAdd(state.TreasuryGold, pending.Amount);
        }

        state.PendingGoldTransfer = null;
        VillageTownService.SaveLocked(state, db);
        return true;
    }

    /// <summary>Reconciles any pending transfer for <paramref name="player"/> if present.</summary>
    public static bool ReconcilePendingIfNeeded(Player player, SaveDatabase? db = null)
    {
        var state = VillageTownService.GetState(player);
        lock (state.Gate)
        {
            if (state.PendingGoldTransfer is null) return false;
            var stash = G.PersonalStashOf(player);
            return ReconcilePendingLocked(state, stash, db);
        }
    }

    /// <summary>Deposits up to <paramref name="amount"/> gold from the player's <see cref="AccountStash"/> into Kingsmarch treasury.</summary>
    public static TransferResult Deposit(Player player, uint amount, SaveDatabase? villageDb = null)
        => Deposit(player, amount, villageDb, VillageTownService.ClockUtcSeconds());

    internal static TransferResult Deposit(Player player, uint amount, SaveDatabase? villageDb, long now)
    {
        if (amount == 0) return new(0, G.PersonalStashOf(player).Gold, false);
        var state = VillageTownService.GetState(player);
        var stash = G.PersonalStashOf(player);
        var db = villageDb ?? Saves.Db;

        if (!ReferenceEquals(db, Saves.Db))
        {
            return DepositTwoPhase(
                state, stash, db, amount, StashKeyOf(player),
                Program.CharacterName(player), player.Character.Account, player.Character.League, now);
        }

        uint actualDeposit = 0;
        uint playerGoldAfter = stash.Gold;
        bool firstDeposit = false;

        lock (state.Gate)
        {
            ReconcilePendingLocked(state, stash, db);
            db.Atomically(() =>
            {
                var beforeSnap = state.ToStoreSnapshot();
                bool beforeDirty = state.Dirty;
                long beforeLastSaved = state.LastSavedUtc;
                db.OnRollback(() =>
                {
                    state.ApplyFromStoreSnapshot(beforeSnap);
                    state.Dirty = beforeDirty;
                    state.LastSavedUtc = beforeLastSaved;
                });

                if (!VillageTownService.SettleMutationLocked(state, now)) return;
                uint treasuryRoom = uint.MaxValue - state.TreasuryGold;
                uint requested = Math.Min(amount, treasuryRoom);
                if (requested == 0) return;

                uint available = stash.Gold;
                actualDeposit = Math.Min(requested, available);
                if (actualDeposit == 0) return;

                if (stash.TrySpendGold(actualDeposit) is not uint after)
                {
                    actualDeposit = 0;
                    return;
                }

                playerGoldAfter = after;
                state.TreasuryGold += actualDeposit;
                if (!state.TutorialFlags.HasFlag(VillageTutorialFlags.FirstGoldDeposited))
                {
                    state.TutorialFlags |= VillageTutorialFlags.FirstGoldDeposited;
                    firstDeposit = true;
                }

                VillageTownService.SaveLocked(state, db, changesOnly: true);
                Saves.FlushSession(Program.CharacterName(player), player.Character.Account, player.Character.League);
            });
        }

        return new(actualDeposit, playerGoldAfter, firstDeposit);
    }

    /// <summary>Withdraws up to <paramref name="amount"/> gold from Kingsmarch treasury into the player's <see cref="AccountStash"/>.</summary>
    public static TransferResult Withdraw(Player player, uint amount, SaveDatabase? villageDb = null)
        => Withdraw(player, amount, villageDb, VillageTownService.ClockUtcSeconds());

    internal static TransferResult Withdraw(Player player, uint amount, SaveDatabase? villageDb, long now)
    {
        if (amount == 0) return new(0, G.PersonalStashOf(player).Gold, false);
        var state = VillageTownService.GetState(player);
        var stash = G.PersonalStashOf(player);
        var db = villageDb ?? Saves.Db;

        if (!ReferenceEquals(db, Saves.Db))
        {
            return WithdrawTwoPhase(
                state, stash, db, amount, StashKeyOf(player),
                Program.CharacterName(player), player.Character.Account, player.Character.League, now);
        }

        uint actualWithdraw = 0;
        uint playerGoldAfter = stash.Gold;

        lock (state.Gate)
        {
            ReconcilePendingLocked(state, stash, db);
            db.Atomically(() =>
            {
                var beforeSnap = state.ToStoreSnapshot();
                bool beforeDirty = state.Dirty;
                long beforeLastSaved = state.LastSavedUtc;
                db.OnRollback(() =>
                {
                    state.ApplyFromStoreSnapshot(beforeSnap);
                    state.Dirty = beforeDirty;
                    state.LastSavedUtc = beforeLastSaved;
                });

                if (!VillageTownService.SettleMutationLocked(state, now)) return;
                uint playerRoom = uint.MaxValue - stash.Gold;
                actualWithdraw = Math.Min(Math.Min(amount, state.TreasuryGold), playerRoom);
                if (actualWithdraw == 0) return;

                state.TreasuryGold -= actualWithdraw;
                if (state.TreasuryGold == 0) state.GoldBurnRemainder = 0;
                playerGoldAfter = stash.AddGold(actualWithdraw);

                VillageTownService.SaveLocked(state, db, changesOnly: true);
                Saves.FlushSession(Program.CharacterName(player), player.Character.Account, player.Character.League);
            });
        }

        return new(actualWithdraw, playerGoldAfter, false);
    }

    /// <summary>
    /// Executes a two-phase journaled Deposit (<see cref="AccountStash"/> → <see cref="VillageStore"/>) across
    /// independent database commits, with optional fault-injection hooks for deterministic crash-recovery tests.
    /// </summary>
    internal static TransferResult DepositTwoPhase(
        VillageTownState state,
        AccountStash stash,
        SaveDatabase villageDb,
        uint amount,
        string stashKey,
        string characterName,
        string? account,
        string? league,
        long nowUtc,
        Action<long>? onAfterPhase1 = null,
        Action<long>? onAfterPhase2 = null)
    {
        uint actualDeposit;
        uint playerGoldAfter = stash.Gold;
        bool firstDeposit = false;

        lock (state.Gate)
        {
            ReconcilePendingLocked(state, stash, villageDb);
            if (!VillageTownService.SettleMutationLocked(state, nowUtc)) return new(0, stash.Gold, false);
            uint treasuryRoom = uint.MaxValue - state.TreasuryGold;
            actualDeposit = Math.Min(Math.Min(amount, treasuryRoom), stash.Gold);
            if (actualDeposit == 0) return new(0, stash.Gold, false);

            long transferId = state.NextGoldTransferId++;

            // Phase 1: Durable intent in VillageStore (treasury NOT credited yet).
            state.PendingGoldTransfer = new PendingGoldTransfer(transferId, GoldTransferDirection.Deposit, actualDeposit, stashKey);
            VillageTownService.SaveLocked(state, villageDb);

            onAfterPhase1?.Invoke(transferId);

            // Phase 2: Debit AccountStash + record receipt atomically in AccountStash's DB.
            bool debited = false;
            Saves.Atomically(() =>
            {
                if (HasStashReceipt(stash, transferId))
                {
                    playerGoldAfter = stash.Gold;
                    debited = true;
                    return;
                }
                if (stash.TrySpendGold(actualDeposit) is not uint after) return;
                RecordStashReceipt(stash, transferId);
                Saves.FlushSession(characterName, account, league);
                playerGoldAfter = after;
                debited = true;
            });

            if (!debited)
            {
                // Stash debit refused — cleanly roll back Phase 1 intent.
                state.PendingGoldTransfer = null;
                VillageTownService.SaveLocked(state, villageDb);
                return new(0, stash.Gold, false);
            }

            onAfterPhase2?.Invoke(transferId);

            // Phase 3: Credit treasury + clear pending intent in VillageStore.
            state.TreasuryGold = SaturatingAdd(state.TreasuryGold, actualDeposit);
            if (!state.TutorialFlags.HasFlag(VillageTutorialFlags.FirstGoldDeposited))
            {
                state.TutorialFlags |= VillageTutorialFlags.FirstGoldDeposited;
                firstDeposit = true;
            }
            state.PendingGoldTransfer = null;
            VillageTownService.SaveLocked(state, villageDb);
        }

        return new(actualDeposit, playerGoldAfter, firstDeposit);
    }

    /// <summary>
    /// Executes a two-phase journaled Withdraw (<see cref="VillageStore"/> → <see cref="AccountStash"/>) across
    /// independent database commits, with optional fault-injection hooks for deterministic crash-recovery tests.
    /// </summary>
    internal static TransferResult WithdrawTwoPhase(
        VillageTownState state,
        AccountStash stash,
        SaveDatabase villageDb,
        uint amount,
        string stashKey,
        string characterName,
        string? account,
        string? league,
        long nowUtc,
        Action<long>? onAfterPhase1 = null,
        Action<long>? onAfterPhase2 = null)
    {
        uint actualWithdraw;
        uint playerGoldAfter = stash.Gold;

        lock (state.Gate)
        {
            ReconcilePendingLocked(state, stash, villageDb);
            if (!VillageTownService.SettleMutationLocked(state, nowUtc)) return new(0, stash.Gold, false);
            uint playerRoom = uint.MaxValue - stash.Gold;
            actualWithdraw = Math.Min(Math.Min(amount, state.TreasuryGold), playerRoom);
            if (actualWithdraw == 0) return new(0, stash.Gold, false);

            long transferId = state.NextGoldTransferId++;

            // Phase 1: Reserve/debit treasury + durable intent in VillageStore.
            state.TreasuryGold -= actualWithdraw;
            if (state.TreasuryGold == 0) state.GoldBurnRemainder = 0;
            state.PendingGoldTransfer = new PendingGoldTransfer(transferId, GoldTransferDirection.Withdraw, actualWithdraw, stashKey);
            VillageTownService.SaveLocked(state, villageDb);

            onAfterPhase1?.Invoke(transferId);

            // Phase 2: Credit AccountStash + record receipt atomically in AccountStash's DB.
            Saves.Atomically(() =>
            {
                if (HasStashReceipt(stash, transferId))
                {
                    playerGoldAfter = stash.Gold;
                    return;
                }
                playerGoldAfter = stash.AddGold(actualWithdraw);
                RecordStashReceipt(stash, transferId);
                Saves.FlushSession(characterName, account, league);
            });

            onAfterPhase2?.Invoke(transferId);

            // Phase 3: Clear pending intent in VillageStore.
            state.PendingGoldTransfer = null;
            VillageTownService.SaveLocked(state, villageDb);
        }

        return new(actualWithdraw, playerGoldAfter, false);
    }

    static bool HasStashReceipt(AccountStash stash, long transferId)
    {
        string? raw = stash.ModuleData(StashReceiptModuleKey);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            var ids = JsonSerializer.Deserialize<List<long>>(raw);
            return ids is not null && ids.Contains(transferId);
        }
        catch (JsonException) { return false; }
    }

    static void RecordStashReceipt(AccountStash stash, long transferId)
    {
        stash.ChangeModuleData(StashReceiptModuleKey, existing =>
        {
            List<long> ids;
            try
            {
                ids = !string.IsNullOrWhiteSpace(existing)
                    ? JsonSerializer.Deserialize<List<long>>(existing) ?? []
                    : [];
            }
            catch (JsonException) { ids = []; }

            if (ids.Contains(transferId)) return null;
            ids.Add(transferId);
            if (ids.Count > MaxRetainedReceipts)
                ids.RemoveRange(0, ids.Count - MaxRetainedReceipts);
            return JsonSerializer.Serialize(ids);
        });
    }

    static uint SaturatingAdd(uint current, uint delta) =>
        (uint)Math.Min((ulong)current + delta, uint.MaxValue);
}

using GameServer.Storage;

/// <summary>
/// League+account-scoped SQLite persistence for Kingsmarch (<c>village_*</c> tables in <c>characters.db</c>,
/// schema in <c>sql/updates/pending_characters/settlers_village.sql</c>). Pure storage plumbing — no game rules.
/// </summary>
public static class VillageStore
{
    public sealed record TownRow(
        string Account,
        string League,
        long TreasuryGold,
        long LastSimulatedUtc,
        long LastRerollUtc,
        long RerollCostGold,
        long SuperRerollCostGold,
        long ShippingSeed,
        long NextWorkerId,
        long NextShipmentId,
        long NextMapRunId,
        long TutorialFlags,
        string StateJson);

    public sealed record ResourceRow(int ResourceId, long Amount, double FractionalProgress);

    public sealed record FarmPlotRow(int PlotIndex, int CropResourceId, double GrowthProgress);

    public sealed record WorkerRow(
        long WorkerId,
        string Name,
        int PortraitId,
        long WagePerHour,
        int AssignedJob,
        int AssignedSlot,
        int Status,
        string SkillsJson);

    public sealed record RecruitRow(
        int SlotIndex,
        string Name,
        int PortraitId,
        long HireCostGold,
        long WagePerHour,
        string SkillsJson);

    public sealed record ShipRow(
        int ShipIndex,
        int State,
        int PortId,
        long DepartedUtc,
        long ArrivalUtc,
        int RiskPercent,
        long ShipmentValue,
        string CargoJson,
        string CrewJson,
        int EventId,
        long RansomGold,
        bool BossPending);

    public sealed record PortQuotaRow(
        int PortId,
        int QuotaIndex,
        int ResourceId,
        long RequiredAmount,
        long FulfilledAmount,
        int BonusPercent);

    public sealed record MapDeviceRow(
        int DeviceIndex,
        int State,
        int ActiveMapSlot,
        long MapStartedUtc,
        long MapDurationSeconds,
        int CompletionPercent,
        int PortalsRemaining,
        bool BossAmbushPending,
        long RansomGold,
        string RunnerIdsJson,
        string SummaryJson);

    public sealed record RewardItemRow(long Id, int SourceKind, int SourceIndex, int SlotX, int SlotY, string ItemJson);

    public sealed record DisenchantQueueRow(
        int SlotIndex,
        long ItemId,
        long DustTotal,
        long DustGranted,
        double DurationSeconds,
        double ElapsedSeconds);

    public sealed record TownSnapshot(
        TownRow Town,
        IReadOnlyList<ResourceRow> Resources,
        IReadOnlyList<FarmPlotRow> FarmPlots,
        IReadOnlyList<WorkerRow> Workers,
        IReadOnlyList<RecruitRow> Recruits,
        IReadOnlyList<ShipRow> Ships,
        IReadOnlyList<PortQuotaRow> PortQuotas,
        IReadOnlyList<MapDeviceRow> MapDevices,
        IReadOnlyList<RewardItemRow> RewardItems,
        IReadOnlyList<DisenchantQueueRow> DisenchantQueue);

    public static (string Account, string League) ScopeOf(Player player)
    {
        string account = string.IsNullOrEmpty(player.Character.Account) ? Program.CharacterName(player) : player.Character.Account;
        string league = string.IsNullOrEmpty(player.Character.League) ? "Standard" : player.Character.League;
        return (account, league);
    }

    public static TownSnapshot? Load(string account, string league) => Load(Saves.Db, account, league);

    public static TownSnapshot? Load(SaveDatabase db, string account, string league) => db.Read(() =>
    {
        TownRow? town = null;
        using (var c = db.Command(
            "SELECT treasury_gold, last_simulated_utc, last_reroll_utc, reroll_cost_gold, super_reroll_cost_gold, " +
            "shipping_seed, next_worker_id, next_shipment_id, next_map_run_id, tutorial_flags, state_json " +
            "FROM village_towns WHERE account = $a AND league = $l",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
        {
            if (r.Read())
            {
                town = new TownRow(
                    account, league,
                    r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4),
                    r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8), r.GetInt64(9),
                    r.GetString(10));
            }
        }
        if (town is null) return null;

        var resources = new List<ResourceRow>();
        using (var c = db.Command(
            "SELECT resource_id, amount, fractional_progress FROM village_resources WHERE account = $a AND league = $l ORDER BY resource_id",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
            while (r.Read()) resources.Add(new(r.GetInt32(0), r.GetInt64(1), r.GetDouble(2)));

        var plots = new List<FarmPlotRow>();
        using (var c = db.Command(
            "SELECT plot_index, crop_resource_id, growth_progress FROM village_farm_plots WHERE account = $a AND league = $l ORDER BY plot_index",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
            while (r.Read()) plots.Add(new(r.GetInt32(0), r.GetInt32(1), r.GetDouble(2)));

        var workers = new List<WorkerRow>();
        using (var c = db.Command(
            "SELECT worker_id, name, portrait_id, wage_per_hour, assigned_job, assigned_slot, status, skills_json " +
            "FROM village_workers WHERE account = $a AND league = $l ORDER BY worker_id",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
            while (r.Read())
                workers.Add(new(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt64(3),
                    r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetString(7)));

        var recruits = new List<RecruitRow>();
        using (var c = db.Command(
            "SELECT slot_index, name, portrait_id, hire_cost_gold, wage_per_hour, skills_json " +
            "FROM village_recruits WHERE account = $a AND league = $l ORDER BY slot_index",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
            while (r.Read())
                recruits.Add(new(r.GetInt32(0), r.GetString(1), r.GetInt32(2), r.GetInt64(3), r.GetInt64(4), r.GetString(5)));

        var ships = new List<ShipRow>();
        using (var c = db.Command(
            "SELECT ship_index, state, port_id, departed_utc, arrival_utc, risk_percent, shipment_value, " +
            "cargo_json, crew_json, event_id, ransom_gold, boss_pending " +
            "FROM village_ships WHERE account = $a AND league = $l ORDER BY ship_index",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
            while (r.Read())
                ships.Add(new(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt64(3), r.GetInt64(4),
                    r.GetInt32(5), r.GetInt64(6), r.GetString(7), r.GetString(8), r.GetInt32(9),
                    r.GetInt64(10), r.GetInt32(11) != 0));

        var quotas = new List<PortQuotaRow>();
        using (var c = db.Command(
            "SELECT port_id, quota_index, resource_id, required_amount, fulfilled_amount, bonus_percent " +
            "FROM village_port_quotas WHERE account = $a AND league = $l ORDER BY port_id, quota_index",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
            while (r.Read())
                quotas.Add(new(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt64(3), r.GetInt64(4), r.GetInt32(5)));

        var devices = new List<MapDeviceRow>();
        using (var c = db.Command(
            "SELECT device_index, state, active_map_slot, map_started_utc, map_duration_seconds, completion_percent, " +
            "portals_remaining, boss_ambush_pending, ransom_gold, runner_ids_json, summary_json " +
            "FROM village_map_devices WHERE account = $a AND league = $l ORDER BY device_index",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
            while (r.Read())
                devices.Add(new(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt64(3), r.GetInt64(4),
                    r.GetInt32(5), r.GetInt32(6), r.GetInt32(7) != 0, r.GetInt64(8), r.GetString(9), r.GetString(10)));

        var rewards = new List<RewardItemRow>();
        using (var c = db.Command(
            "SELECT id, source_kind, source_index, slot_x, slot_y, item_json " +
            "FROM village_reward_items WHERE account = $a AND league = $l ORDER BY id",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
            while (r.Read())
                rewards.Add(new(r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetString(5)));

        var disenchant = new List<DisenchantQueueRow>();
        using (var c = db.Command(
            "SELECT slot_index, item_id, dust_total, dust_granted, duration_seconds, elapsed_seconds " +
            "FROM village_disenchant_queue WHERE account = $a AND league = $l ORDER BY slot_index",
            ("$a", account), ("$l", league)))
        using (var r = c.ExecuteReader())
            while (r.Read())
                disenchant.Add(new(r.GetInt32(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetDouble(4), r.GetDouble(5)));

        return new TownSnapshot(town, resources, plots, workers, recruits, ships, quotas, devices, rewards, disenchant);
    });

    public static void Save(TownSnapshot snapshot) => Save(Saves.Db, snapshot);

    public static void Save(SaveDatabase db, TownSnapshot snapshot) =>
        db.Atomically(() => WriteSnapshot(db, snapshot, null));

    /// <summary>Checkpoints a live town's pending changes against the rows visible in the caller's transaction.</summary>
    public static void SaveChanges(SaveDatabase db, TownSnapshot snapshot) => db.Atomically(() =>
        WriteSnapshot(db, snapshot, Load(db, snapshot.Town.Account, snapshot.Town.League)));

    static void WriteSnapshot(SaveDatabase db, TownSnapshot snapshot, TownSnapshot? stored)
    {
        var t = snapshot.Town;
        string a = t.Account, l = t.League;

        if (t != stored?.Town)
        {
            using var c = db.Command(
                "INSERT INTO village_towns (account, league, treasury_gold, last_simulated_utc, last_reroll_utc, " +
                "reroll_cost_gold, super_reroll_cost_gold, shipping_seed, next_worker_id, next_shipment_id, " +
                "next_map_run_id, tutorial_flags, state_json) " +
                "VALUES ($a, $l, $gold, $sim, $reroll, $rc, $src, $seed, $nwid, $nsid, $nmid, $tf, $sj) " +
                "ON CONFLICT(account, league) DO UPDATE SET " +
                "treasury_gold = excluded.treasury_gold, last_simulated_utc = excluded.last_simulated_utc, " +
                "last_reroll_utc = excluded.last_reroll_utc, reroll_cost_gold = excluded.reroll_cost_gold, " +
                "super_reroll_cost_gold = excluded.super_reroll_cost_gold, shipping_seed = excluded.shipping_seed, " +
                "next_worker_id = excluded.next_worker_id, next_shipment_id = excluded.next_shipment_id, " +
                "next_map_run_id = excluded.next_map_run_id, tutorial_flags = excluded.tutorial_flags, " +
                "state_json = excluded.state_json",
                ("$a", a), ("$l", l), ("$gold", t.TreasuryGold), ("$sim", t.LastSimulatedUtc), ("$reroll", t.LastRerollUtc),
                ("$rc", t.RerollCostGold), ("$src", t.SuperRerollCostGold), ("$seed", t.ShippingSeed),
                ("$nwid", t.NextWorkerId), ("$nsid", t.NextShipmentId), ("$nmid", t.NextMapRunId),
                ("$tf", t.TutorialFlags), ("$sj", t.StateJson));
            c.ExecuteNonQuery();
        }

        WriteResources(db, a, l, snapshot.Resources, stored?.Resources);

        foreach (var row in RowsToReplace(db, "village_farm_plots", a, l, snapshot.FarmPlots, stored?.FarmPlots,
            "plot_index = $id", row => row.PlotIndex))
        {
            using var c = db.Command(
                "INSERT INTO village_farm_plots (account, league, plot_index, crop_resource_id, growth_progress) VALUES ($a, $l, $p, $crop, $gp)",
                ("$a", a), ("$l", l), ("$p", row.PlotIndex), ("$crop", row.CropResourceId), ("$gp", row.GrowthProgress));
            c.ExecuteNonQuery();
        }

        foreach (var row in RowsToReplace(db, "village_workers", a, l, snapshot.Workers, stored?.Workers,
            "worker_id = $id", row => row.WorkerId))
        {
            using var c = db.Command(
                "INSERT INTO village_workers (account, league, worker_id, name, portrait_id, wage_per_hour, assigned_job, assigned_slot, status, skills_json) " +
                "VALUES ($a, $l, $id, $n, $p, $w, $j, $s, $st, $sk)",
                ("$a", a), ("$l", l), ("$id", row.WorkerId), ("$n", row.Name), ("$p", row.PortraitId),
                ("$w", row.WagePerHour), ("$j", row.AssignedJob), ("$s", row.AssignedSlot), ("$st", row.Status), ("$sk", row.SkillsJson));
            c.ExecuteNonQuery();
        }

        foreach (var row in RowsToReplace(db, "village_recruits", a, l, snapshot.Recruits, stored?.Recruits,
            "slot_index = $id", row => row.SlotIndex))
        {
            using var c = db.Command(
                "INSERT INTO village_recruits (account, league, slot_index, name, portrait_id, hire_cost_gold, wage_per_hour, skills_json) " +
                "VALUES ($a, $l, $s, $n, $p, $hc, $w, $sk)",
                ("$a", a), ("$l", l), ("$s", row.SlotIndex), ("$n", row.Name), ("$p", row.PortraitId),
                ("$hc", row.HireCostGold), ("$w", row.WagePerHour), ("$sk", row.SkillsJson));
            c.ExecuteNonQuery();
        }

        foreach (var row in RowsToReplace(db, "village_ships", a, l, snapshot.Ships, stored?.Ships,
            "ship_index = $id", row => row.ShipIndex))
        {
            using var c = db.Command(
                "INSERT INTO village_ships (account, league, ship_index, state, port_id, departed_utc, arrival_utc, " +
                "risk_percent, shipment_value, cargo_json, crew_json, event_id, ransom_gold, boss_pending) " +
                "VALUES ($a, $l, $si, $st, $p, $dep, $arr, $risk, $val, $cg, $cr, $ev, $rg, $bp)",
                ("$a", a), ("$l", l), ("$si", row.ShipIndex), ("$st", row.State), ("$p", row.PortId),
                ("$dep", row.DepartedUtc), ("$arr", row.ArrivalUtc), ("$risk", row.RiskPercent), ("$val", row.ShipmentValue),
                ("$cg", row.CargoJson), ("$cr", row.CrewJson), ("$ev", row.EventId), ("$rg", row.RansomGold), ("$bp", row.BossPending ? 1 : 0));
            c.ExecuteNonQuery();
        }

        foreach (var row in RowsToReplace(db, "village_port_quotas", a, l, snapshot.PortQuotas, stored?.PortQuotas,
            "port_id = $id AND quota_index = $slot", row => row.PortId, row => row.QuotaIndex))
        {
            using var c = db.Command(
                "INSERT INTO village_port_quotas (account, league, port_id, quota_index, resource_id, required_amount, fulfilled_amount, bonus_percent) " +
                "VALUES ($a, $l, $p, $qi, $r, $req, $ful, $bp)",
                ("$a", a), ("$l", l), ("$p", row.PortId), ("$qi", row.QuotaIndex), ("$r", row.ResourceId),
                ("$req", row.RequiredAmount), ("$ful", row.FulfilledAmount), ("$bp", row.BonusPercent));
            c.ExecuteNonQuery();
        }

        foreach (var row in RowsToReplace(db, "village_map_devices", a, l, snapshot.MapDevices, stored?.MapDevices,
            "device_index = $id", row => row.DeviceIndex))
        {
            using var c = db.Command(
                "INSERT INTO village_map_devices (account, league, device_index, state, active_map_slot, map_started_utc, " +
                "map_duration_seconds, completion_percent, portals_remaining, boss_ambush_pending, ransom_gold, runner_ids_json, summary_json) " +
                "VALUES ($a, $l, $di, $st, $slot, $ms, $md, $cp, $pr, $bap, $rg, $rj, $sj)",
                ("$a", a), ("$l", l), ("$di", row.DeviceIndex), ("$st", row.State), ("$slot", row.ActiveMapSlot),
                ("$ms", row.MapStartedUtc), ("$md", row.MapDurationSeconds), ("$cp", row.CompletionPercent),
                ("$pr", row.PortalsRemaining), ("$bap", row.BossAmbushPending ? 1 : 0), ("$rg", row.RansomGold),
                ("$rj", row.RunnerIdsJson), ("$sj", row.SummaryJson));
            c.ExecuteNonQuery();
        }

        if (stored is null || !SameRewards(snapshot.RewardItems, stored.RewardItems))
            SaveRewardItems(db, a, l, snapshot.RewardItems);

        foreach (var row in RowsToReplace(db, "village_disenchant_queue", a, l, snapshot.DisenchantQueue, stored?.DisenchantQueue,
            "slot_index = $id", row => row.SlotIndex))
        {
            using var c = db.Command(
                "INSERT INTO village_disenchant_queue (account, league, slot_index, item_id, dust_total, dust_granted, duration_seconds, elapsed_seconds) " +
                "VALUES ($a, $l, $s, $id, $dt, $dg, $dur, $el)",
                ("$a", a), ("$l", l), ("$s", row.SlotIndex), ("$id", row.ItemId),
                ("$dt", row.DustTotal), ("$dg", row.DustGranted), ("$dur", row.DurationSeconds), ("$el", row.ElapsedSeconds));
            c.ExecuteNonQuery();
        }
    }

    static IReadOnlyList<T> RowsToReplace<T>(SaveDatabase db, string table, string account, string league,
        IReadOnlyList<T> rows, IReadOnlyList<T>? stored, string keyPredicate, Func<T, long> key, Func<T, long>? slot = null)
    {
        if (stored is not null && rows.Count == stored.Count)
        {
            List<int>? changed = null;
            for (int i = 0; i < rows.Count; i++)
                if (!EqualityComparer<T>.Default.Equals(rows[i], stored[i]))
                    (changed ??= []).Add(i);
            if (changed is null) return [];
            if (changed.Count < rows.Count)
            {
                // Delete the old keys before inserting any new rows, including when two slots exchanged keys.
                using var delete = db.Command($"DELETE FROM {table} WHERE account = $a AND league = $l AND {keyPredicate}",
                    ("$a", account), ("$l", league));
                var idParameter = delete.Parameters.AddWithValue("$id", 0L);
                var slotParameter = slot is null ? null : delete.Parameters.AddWithValue("$slot", 0L);
                var replacements = new List<T>(changed.Count);
                foreach (int i in changed)
                {
                    idParameter.Value = key(stored[i]);
                    if (slot is not null) slotParameter!.Value = slot(stored[i]);
                    delete.ExecuteNonQuery();
                    replacements.Add(rows[i]);
                }
                return replacements;
            }
        }
        DeleteScoped(db, table, account, league);
        return rows;
    }

    static bool SameRewards(IReadOnlyList<RewardItemRow> rows, IReadOnlyList<RewardItemRow> stored)
    {
        // SQLite assigns its own IDs on insertion. The saved reward is its payload and its position in the list.
        if (rows.Count != stored.Count) return false;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var old = stored[i];
            if (row.SourceKind != old.SourceKind || row.SourceIndex != old.SourceIndex ||
                row.SlotX != old.SlotX || row.SlotY != old.SlotY || row.ItemJson != old.ItemJson)
                return false;
        }
        return true;
    }

    static void WriteResources(SaveDatabase db, string account, string league,
        IReadOnlyList<ResourceRow> rows, IReadOnlyList<ResourceRow>? stored)
    {
        // The live town emits resources in resource_id order. A different key set needs a full replacement.
        if (stored is not null && (stored.Count != rows.Count ||
            !stored.Select(row => row.ResourceId).SequenceEqual(rows.Select(row => row.ResourceId))))
            stored = null;
        if (stored is null) DeleteScoped(db, "village_resources", account, league);
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (stored is not null && row == stored[i]) continue;
            using var c = db.Command(stored is not null
                ? "UPDATE village_resources SET amount = $amt, fractional_progress = $fp WHERE account = $a AND league = $l AND resource_id = $r"
                : "INSERT INTO village_resources (account, league, resource_id, amount, fractional_progress) VALUES ($a, $l, $r, $amt, $fp)",
                ("$a", account), ("$l", league), ("$r", row.ResourceId), ("$amt", row.Amount), ("$fp", row.FractionalProgress));
            c.ExecuteNonQuery();
        }
    }

    /// <summary>Replaces the reward rows for one account and league, preserving their order.</summary>
    public static void SaveRewardItems(SaveDatabase db, string account, string league, IReadOnlyList<RewardItemRow> rows) => db.Atomically(() =>
    {
        DeleteScoped(db, "village_reward_items", account, league);
        foreach (var row in rows)
        {
            using var c = db.Command(
                "INSERT INTO village_reward_items (account, league, source_kind, source_index, slot_x, slot_y, item_json) " +
                "VALUES ($a, $l, $sk, $si, $x, $y, $ij)",
                ("$a", account), ("$l", league), ("$sk", row.SourceKind), ("$si", row.SourceIndex),
                ("$x", row.SlotX), ("$y", row.SlotY), ("$ij", row.ItemJson));
            c.ExecuteNonQuery();
        }
    });

    /// <summary>Records a resource balance for an existing town inside the caller's save transaction.</summary>
    public static void SetResourceBalance(SaveDatabase db, string account, string league, int resourceId, uint amount)
    {
        using var command = db.Command(
            "INSERT INTO village_resources (account, league, resource_id, amount, fractional_progress) VALUES ($a, $l, $r, $amt, 0) " +
            "ON CONFLICT(account, league, resource_id) DO UPDATE SET amount = excluded.amount",
            ("$a", account), ("$l", league), ("$r", resourceId), ("$amt", (long)amount));
        command.ExecuteNonQuery();
    }

    /// <summary>Atomically adjusts a single resource balance (e.g. map ore claim or Refiner's Bargain grant)
    /// and ensures a <c>village_towns</c> row exists for the scope.</summary>
    public static long AddResource(string account, string league, int resourceId, long delta) =>
        AddResource(Saves.Db, account, league, resourceId, delta);

    public static long AddResource(SaveDatabase db, string account, string league, int resourceId, long delta) => db.Atomically(() =>
    {
        using (var ensure = db.Command(
            "INSERT OR IGNORE INTO village_towns (account, league, last_simulated_utc) VALUES ($a, $l, $now)",
            ("$a", account), ("$l", league), ("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds())))
            ensure.ExecuteNonQuery();

        using (var upsert = db.Command(
            "INSERT INTO village_resources (account, league, resource_id, amount, fractional_progress) " +
            "VALUES ($a, $l, $r, max(0, $d), 0.0) " +
            "ON CONFLICT(account, league, resource_id) DO UPDATE SET amount = max(0, amount + $d)",
            ("$a", account), ("$l", league), ("$r", resourceId), ("$d", delta)))
            upsert.ExecuteNonQuery();

        using var read = db.Command(
            "SELECT amount FROM village_resources WHERE account = $a AND league = $l AND resource_id = $r",
            ("$a", account), ("$l", league), ("$r", resourceId));
        return Convert.ToInt64(read.ExecuteScalar());
    });

    static void DeleteScoped(SaveDatabase db, string table, string account, string league)
    {
        using var c = db.Command($"DELETE FROM {table} WHERE account = $a AND league = $l", ("$a", account), ("$l", league));
        c.ExecuteNonQuery();
    }
}

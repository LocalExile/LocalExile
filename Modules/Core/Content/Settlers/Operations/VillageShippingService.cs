using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Settlers.Operations;

/// <summary>
/// Kingsmarch Shipping (3 ships, 6 destination ports, Port Quotas, Risk/Failures, Pirate Commandeering, and Barter Rewards).
/// <para>
/// Implements exact 3.29.3c client formulas verified in <c>Client/Game.exe</c>:
/// shipment value &amp; dust multiplier (<c>0x1424c60e0</c>), risk % (<c>0x1417698e0</c>), travel time (<c>0x1424c7c10</c>),
/// <c>VillageShippingFailures</c> rows 1..20 indexing <c>VillageExports</c> 0..15, and port quotas bit-swap (<c>0x1417685b0</c>).
/// All state reads/mutations flow exclusively through <see cref="IOperationsHost"/> using <c>town-idle</c>'s exact
/// <c>ShipCargoBlob</c> schema and state enum (<c>3 = Commandeered</c>).
/// </para>
/// </summary>
public sealed class VillageShippingService(IOperationsHost host)
{
    // Serializes final reward planning/callbacks/commit and quota rerolls per town through an async reservation
    // (never held across a waiting lock, callback, or network send) and bounds the registry by active users.
    sealed class TownShippingEntry
    {
        public readonly object Sync = new();
        public TaskCompletionSource? Active;
        public int Users;
        public bool Removed;
    }
    static readonly ConcurrentDictionary<string, TownShippingEntry> TownShippingGates = new();
    static (string Key, TownShippingEntry Entry) RentTownShipping(string account, string league)
    {
        string key = account + "\n" + league;
        while (true)
        {
            var entry = TownShippingGates.GetOrAdd(key, _ => new TownShippingEntry());
            lock (entry.Sync)
            {
                if (entry.Removed) continue;
                entry.Users++;
                return (key, entry);
            }
        }
    }
    static void ReturnTownShipping(string key, TownShippingEntry entry)
    {
        bool remove = false;
        lock (entry.Sync)
        {
            entry.Users--;
            if (entry.Users <= 0)
            {
                entry.Removed = true;
                remove = true;
            }
        }
        if (remove) ((ICollection<KeyValuePair<string, TownShippingEntry>>)TownShippingGates)
            .Remove(new(key, entry));
    }
    static async Task<TaskCompletionSource> ReserveTownShippingAsync(TownShippingEntry entry)
    {
        while (true)
        {
            Task? wait = null;
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (entry.Sync)
            {
                if (entry.Active is null)
                {
                    entry.Active = tcs;
                    return tcs;
                }
                wait = entry.Active.Task;
            }
            try { await wait; } catch { }
        }
    }
    static TaskCompletionSource? TryReserveTownShipping(TownShippingEntry entry)
    {
        lock (entry.Sync)
        {
            if (entry.Active is not null) return null;
            entry.Active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return entry.Active;
        }
    }
    static void ReleaseTownShipping(TownShippingEntry entry, TaskCompletionSource reservation)
    {
        lock (entry.Sync)
            if (ReferenceEquals(entry.Active, reservation)) entry.Active = null;
        reservation.TrySetResult();
    }

    // Matches town-idle VillageTownState.TownShip.State enum (0=Idle, 1=Sailing, 2=Returned/RewardsReady, 3=Commandeered).
    public const int ShipStateIdle = 0;
    public const int ShipStateSailing = 1;
    public const int ShipStateReturned = 2;
    public const int ShipStateCommandeered = 3;
    const int ShipStateResolving = 4;

    internal static byte[] IdleShipUpdate(byte index) =>
        InstanceVillage.ShipUpdate(index, 0, InstanceVillage.NoneRow, []);

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Exact match to town-idle's VillageTownState.ShipCargoBlob.
    sealed record ShipCargoBlob(uint[] Exports, uint Elapsed, uint Total, double? ElapsedSec = null);

    static readonly string[] CommonCurrencyNames =
    [
        "Orb of Transmutation", "Orb of Augmentation", "Orb of Alteration", "Orb of Chance",
        "Orb of Alchemy", "Chromatic Orb", "Jeweller's Orb", "Orb of Fusing",
        "Orb of Scouring", "Orb of Binding", "Glassblower's Bauble",
        "Gemcutter's Prism", "Blessed Orb", "Chaos Orb", "Orb of Regret", "Vaal Orb",
        "Regal Orb", "Orb of Unmaking", "Instilling Orb", "Enkindling Orb",
    ];

    static readonly string[] MidCurrencyNames =
    [
        "Chaos Orb", "Vaal Orb", "Regal Orb", "Orb of Regret", "Orb of Scouring",
        "Ancient Orb", "Orb of Annulment",
        "Exalted Orb", "Eldritch Chaos Orb", "Eldritch Exalted Orb", "Eldritch Orb of Annulment",
    ];

    static readonly string[] HighCurrencyNames =
    [
        "Exalted Orb", "Divine Orb", "Orb of Annulment", "Sacred Orb", "Fracturing Shard",
        "Mirror Shard",
    ];

    public static string SerializeCargoBlob(uint[] exports, uint elapsed, uint total, double? elapsedSec = null)
    {
        var arr = new uint[OperationsData.ExportCount];
        Array.Copy(exports, arr, Math.Min(exports.Length, arr.Length));
        return JsonSerializer.Serialize(new ShipCargoBlob(arr, elapsed, total, elapsedSec), JsonOpts);
    }

    static (uint[] Exports, uint Elapsed, uint Total, double? ElapsedSec) ParseCargoBlob(string cargoJson)
    {
        var exports = new uint[OperationsData.ExportCount];
        uint elapsed = 0, total = 0;
        double? elapsedSec = null;
        if (string.IsNullOrWhiteSpace(cargoJson)) return (exports, elapsed, total, elapsedSec);
        try
        {
            using var doc = JsonDocument.Parse(cargoJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if ((doc.RootElement.TryGetProperty("exports", out var ex) || doc.RootElement.TryGetProperty("Exports", out ex))
                    && ex.ValueKind == JsonValueKind.Array)
                {
                    int i = 0;
                    foreach (var el in ex.EnumerateArray())
                    {
                        if (i >= exports.Length) break;
                        if (el.TryGetUInt32(out uint v)) exports[i] = v;
                        i++;
                    }
                }
                if ((doc.RootElement.TryGetProperty("elapsed", out var elProp) || doc.RootElement.TryGetProperty("Elapsed", out elProp))
                    && elProp.TryGetUInt32(out uint elVal))
                    elapsed = elVal;
                if ((doc.RootElement.TryGetProperty("total", out var totProp) || doc.RootElement.TryGetProperty("Total", out totProp))
                    && totProp.TryGetUInt32(out uint totVal))
                    total = totVal;
                if ((doc.RootElement.TryGetProperty("elapsedSec", out var secProp) || doc.RootElement.TryGetProperty("ElapsedSec", out secProp))
                    && secProp.TryGetDouble(out double secVal) && secVal >= 0.0)
                    elapsedSec = secVal;
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (i >= exports.Length) break;
                    if (el.TryGetUInt32(out uint v)) exports[i] = v;
                    i++;
                }
            }
        }
        catch { }
        return (exports, elapsed, total, elapsedSec);
    }

    public static uint[] ParseCargo(string cargoJson) => ParseCargoBlob(cargoJson).Exports;

    static readonly string[] ShipmentDustMultInputs = ["base_val", "dust"];
    static readonly string[] ShipmentRiskInputs = ["eff_val", "expected_ship", "crew_power", "expected_crew", "risk_mult"];
    static readonly string[] ShipmentTravelSecInputs = ["progress_target", "speed_stat", "speed_mult"];

    /// <summary>Exact shipment value formula (<c>0x1424c60e0</c>).</summary>
    public static (ulong BaseValue, double DustMultiplier, ulong ShipmentValue) ComputeShipmentValue(ReadOnlySpan<uint> exportAmounts)
    {
        OperationsData.EnsureLoaded();
        var exports = OperationsData.Exports;
        ulong baseValue = 0;
        int limit = Math.Min(exportAmounts.Length, Math.Min(exports.Length, OperationsData.MagicDustExportRow));
        for (int i = 0; i < limit; i++)
            baseValue += (ulong)exportAmounts[i] * (ulong)Math.Max(0, exports[i].ShippingValue);

        ulong dust = exportAmounts.Length > OperationsData.MagicDustExportRow
            ? exportAmounts[OperationsData.MagicDustExportRow]
            : 0ul;

        double dustMult;
        if (baseValue == 0)
            dustMult = 1.0;
        else if (dust <= baseValue)
            dustMult = (baseValue + dust) / (double)baseValue;
        else
            dustMult = Math.Sqrt(dust / (double)baseValue) + 1.0;
        if (Quantities.HasOverrides)
            dustMult = Math.Max(0, Quantities.OfDouble("settlers_shipment_dust_multiplier", dustMult,
                ShipmentDustMultInputs, [baseValue, dust]));

        ulong total = (ulong)Math.Round(baseValue * dustMult);
        return (baseValue, dustMult, total);
    }

    /// <summary>Exact risk % formula (<c>0x1417698e0</c>, UI <c>0x14057f050</c>) scaled by <see cref="SettlersSettings.ShippingRiskMultiplier"/>.</summary>
    public static int ComputeRiskPercent(ulong shipmentValue, int portRow, int crewPower, int crewCount, double riskMultiplierSetting)
    {
        OperationsData.EnsureLoaded();
        if (crewCount <= 0) return 0;
        var port = portRow >= 1 && portRow < OperationsData.Ports.Length ? OperationsData.Ports[portRow] : OperationsData.Ports[1];
        double clampedVal = Math.Clamp((double)shipmentValue, 1.0, 5_000_000.0);
        double effVal = Math.Max(1.0, port.RiskMultiplier * clampedVal);
        double expectedCrew = Math.Max(1.0, OperationsData.ExpectedCrewValue);
        double expectedShip = Math.Max(1.0, OperationsData.ExpectedShipmentValue);
        double success = Math.Pow(Math.Max(0, crewPower) / expectedCrew, 1.1) * Math.Pow(expectedShip / effVal, 0.5) * 0.9 * 100.0;
        int successPct = Math.Clamp((int)Math.Round(success), 0, 100);
        int baseRisk = 100 - successPct;
        int code = Math.Clamp((int)Math.Round(baseRisk * Math.Max(0.0, riskMultiplierSetting)), 0, 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("settlers_shipment_risk_pct", code, ShipmentRiskInputs,
                [effVal, expectedShip, crewPower, expectedCrew, riskMultiplierSetting]), 0, 100);
    }

    /// <summary>Exact travel target and duration (<c>0x1424c7c10</c>) scaled by <see cref="SettlersSettings.ShippingSpeedMultiplier"/>.</summary>
    public static (uint ProgressTarget, uint TravelSeconds) ComputeTravelTime(int portRow, int shippingSpeedStat, double speedMultiplierSetting)
    {
        OperationsData.EnsureLoaded();
        var port = portRow >= 1 && portRow < OperationsData.Ports.Length ? OperationsData.Ports[portRow] : OperationsData.Ports[1];
        uint progressTarget = (uint)(((port.DistanceFromPort / 20) + 100) * 6000);
        double rate = Math.Max(1.0, (100.0 + shippingSpeedStat) * Math.Max(0.01, speedMultiplierSetting));
        uint travelSec = (uint)Math.Max(1, Math.Ceiling(progressTarget / rate));
        if (Quantities.HasOverrides)
            travelSec = (uint)Math.Clamp(Quantities.OfDouble("settlers_shipping_travel_sec", travelSec,
                ShipmentTravelSecInputs, [progressTarget, shippingSpeedStat, speedMultiplierSetting]), 1, uint.MaxValue);
        return (progressTarget, travelSec);
    }

    public static InstanceVillage.TimerState[] BuildShipTimers(VillageStore.TownSnapshot snap, ulong nowUtc)
    {
        var timers = new InstanceVillage.TimerState[OperationsData.ShipCount];
        foreach (var s in snap.Ships)
        {
            if (s.ShipIndex < 0 || s.ShipIndex >= timers.Length) continue;
            if (s.State == ShipStateSailing)
            {
                var (_, elapsed, total, elapsedSec) = ParseCargoBlob(s.CargoJson);
                var (defaultTarget, _) = ComputeTravelTime(s.PortId, 0, 1.0);
                uint target = total > 0 ? total : defaultTarget;
                uint elapsedProg = total > 0
                    ? Math.Min(elapsed, target)
                    : (elapsedSec is double sec && s.ArrivalUtc > s.DepartedUtc
                        ? (uint)Math.Clamp((long)Math.Round(target * (sec / Math.Max(1L, s.ArrivalUtc - s.DepartedUtc))), 0, target)
                        : 0u);
                timers[s.ShipIndex] = new InstanceVillage.TimerState(elapsedProg, target);
            }
            else if (s.State is ShipStateReturned or ShipStateCommandeered)
            {
                var (target, _) = ComputeTravelTime(s.PortId, 0, 1.0);
                timers[s.ShipIndex] = new InstanceVillage.TimerState(target, target);
            }
        }
        return timers;
    }

    public static (byte Slot1Based, byte Flag) GetShipKidnapState(VillageStore.TownSnapshot snap)
    {
        foreach (var s in snap.Ships)
            if (s.BossPending && s.State == ShipStateCommandeered && s.ShipIndex is >= 0 and < OperationsData.ShipCount)
                return ((byte)(s.ShipIndex + 1), 0);
        return (0, 0);
    }

    /// <summary>Ensures all 6 ports have 3 quotas persisted and sends <c>0x02</c> + <c>0x03</c> to the client.</summary>
    public async Task SyncAllShipsAndQuotasAsync(Player player)
    {
        OperationsData.EnsureLoaded();
        var (account, league) = VillageStore.ScopeOf(player);
        var (ships, quotasByPort) = host.MutateSnapshot(account, league, snap =>
        {
            var ensured = EnsurePortQuotas(snap);
            var byPort = new Dictionary<int, List<VillageStore.PortQuotaRow>>();
            foreach (var q in ensured.PortQuotas)
                (byPort.TryGetValue(q.PortId, out var l) ? l : byPort[q.PortId] = []).Add(q);
            return (ReferenceEquals(ensured, snap) ? null : ensured, (ensured.Ships.ToList(), byPort));
        }, persistNow: true);

        for (int i = 0; i < OperationsData.ShipCount; i++)
        {
            var ship = ships.FirstOrDefault(s => s.ShipIndex == i);
            if (ship is null || ship.State == ShipStateIdle)
            {
                await Send(player, IdleShipUpdate((byte)i), $"0x02c9 village idle ship {i}");
                continue;
            }
            byte portRow = ship.PortId is >= 1 and <= OperationsData.PortCount
                ? (byte)ship.PortId
                : InstanceVillage.NoneRow;
            byte failRow = ship is { EventId: > 0 } ? (byte)ship.EventId : InstanceVillage.NoneRow;
            uint[] cargo = ParseCargo(ship.CargoJson);
            await Send(player, InstanceVillage.ShipUpdate((byte)i, portRow, failRow, cargo),
                $"0x02c9 village ShipUpdate(ship={i}, port={portRow}, fail={failRow})");
        }

        for (int portRow = 1; portRow <= OperationsData.PortCount; portRow++)
        {
            var slots = BuildQuotaWireSlots(quotasByPort.GetValueOrDefault(portRow));
            await Send(player, InstanceVillage.PortQuotas((byte)(portRow - 1), slots),
                $"0x02c9 village PortQuotas(portIdx={portRow - 1})");
        }
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x06</c>: SendShipment (atomic check + resource deduction + ship launch in one lock).</summary>
    public async Task<bool> HandleSendShipmentAsync(Player player, InstanceVillage.SendShipmentCommand cmd)
    {
        OperationsData.EnsureLoaded();
        if (cmd.ShipIndex >= OperationsData.ShipCount) return true;
        if (cmd.PortRow < 1 || cmd.PortRow > OperationsData.PortCount) return true;

        var (account, league) = VillageStore.ScopeOf(player);
        var (_, _, shipmentValue) = ComputeShipmentValue(cmd.ExportAmounts);
        if (shipmentValue < OperationsData.MinShipmentValue || shipmentValue > OperationsData.MaxShipmentValue)
        {
            if (player.Commands is { } cmds)
                await cmds.Reply($"Shipment value ({shipmentValue:N0}) must be between {OperationsData.MinShipmentValue:N0} and {OperationsData.MaxShipmentValue:N0}.");
            return true;
        }

        var costs = new List<(int ResourceId, uint Amount)>();
        var exports = OperationsData.Exports;
        for (int i = 0; i < OperationsData.ExportCount && i < cmd.ExportAmounts.Length; i++)
        {
            uint amt = cmd.ExportAmounts[i];
            if (amt == 0) continue;
            int resRow = i < exports.Length ? exports[i].ResourceRow : OperationsData.DefaultExportToResource[i];
            costs.Add((resRow, amt));
        }

        var settings = host.Settings;
        var (progressTarget, travelSec) = ComputeTravelTime(cmd.PortRow, 0, settings.ShippingSpeedMultiplier);
        long now = host.ClockUtcSeconds;
        long arrival = now + travelSec;
        byte shipJobRow = (byte)(OperationsData.JobShippingFirst + cmd.ShipIndex);

        var launch = host.MutateSnapshot<(string? Error, int RiskPct)>(account, league, snap =>
        {
            // Check uncollected rewards, idle ship, assigned crew, and deduct resources ATOMICALLY inside one lock.
            if (snap.RewardItems.Any(r => r.SourceKind == VillageRewardsService.SourceShipping && r.SourceIndex == cmd.ShipIndex))
                return (null, ("Claim or discard this ship's previous rewards before sending a new shipment.", 0));

            var ship = snap.Ships.FirstOrDefault(s => s.ShipIndex == cmd.ShipIndex);
            if (ship is not null && ship.State != ShipStateIdle)
                return (null, ("This ship is already busy.", 0));

            var crew = new List<(long Id, int ShipRank)>();
            foreach (var w in snap.Workers)
            {
                if (w.Status == 0 && (byte)w.AssignedJob == shipJobRow)
                {
                    var (_, _, shipRank) = StandaloneOperationsHost.ParseWorkerRanks(w.SkillsJson);
                    crew.Add((w.WorkerId, shipRank));
                }
            }
            if (crew.Count == 0)
                return (null, ("Assign at least one sailor to this ship before sending a shipment.", 0));

            if (!StandaloneOperationsHost.TryDeductResourcesFromSnapshot(snap, costs, out var afterSpend))
                return (null, ("Not enough resources in Kingsmarch storage for this shipment.", 0));

            int crewPower = crew.Sum(c => OperationsData.WorkerPowerForRank(c.ShipRank));
            int riskPct = ComputeRiskPercent(shipmentValue, cmd.PortRow, crewPower, crew.Count, settings.ShippingRiskMultiplier);
            string cargoJson = SerializeCargoBlob(cmd.ExportAmounts, 0, progressTarget, 0.0);
            string crewJson = JsonSerializer.Serialize(crew.Select(c => c.Id).ToArray());

            var ships = afterSpend.Ships.Where(s => s.ShipIndex != cmd.ShipIndex).ToList();
            ships.Add(new VillageStore.ShipRow(
                cmd.ShipIndex,
                ShipStateSailing,
                cmd.PortRow,
                now,
                arrival,
                riskPct,
                (long)shipmentValue,
                cargoJson,
                crewJson,
                0,
                0,
                false));
            ships.Sort((a, b) => a.ShipIndex.CompareTo(b.ShipIndex));

            var next = afterSpend with
            {
                Town = afterSpend.Town with { NextShipmentId = afterSpend.Town.NextShipmentId + 1 },
                Ships = ships,
            };
            return (next, (null, riskPct));
        }, persistNow: true);

        if (launch.Error is { } err)
        {
            if (player.Commands is { } cmds) await cmds.Reply(err);
            return true;
        }

        await Send(player, InstanceVillage.ShipUpdate(cmd.ShipIndex, cmd.PortRow, InstanceVillage.NoneRow, cmd.ExportAmounts),
            $"0x02c9 village ShipUpdate(ship={cmd.ShipIndex}, port={cmd.PortRow}, val={shipmentValue}, risk={launch.RiskPct}%, eta={travelSec}s)");
        await host.SyncFullVillageStateAsync(player);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x07</c>: AbandonOrCancelShipment.</summary>
    public async Task<bool> HandleCancelShipmentAsync(Player player, InstanceVillage.AbandonOrCancelShipmentCommand cmd)
    {
        if (cmd.ShipIndex >= OperationsData.ShipCount) return true;
        var (account, league) = VillageStore.ScopeOf(player);
        bool cancelled = host.MutateSnapshot(account, league, snap =>
        {
            var ship = snap.Ships.FirstOrDefault(s => s.ShipIndex == cmd.ShipIndex);
            if (ship is null || ship.State != ShipStateSailing) return (null, false);
            var ships = snap.Ships.Where(s => s.ShipIndex != cmd.ShipIndex).ToList();
            ships.Add(new VillageStore.ShipRow(cmd.ShipIndex, ShipStateIdle, 0, 0, 0, 0, 0,
                SerializeCargoBlob(new uint[OperationsData.ExportCount], 0, 0), "[]", 0, 0, false));
            ships.Sort((a, b) => a.ShipIndex.CompareTo(b.ShipIndex));
            return (snap with { Ships = ships }, true);
        }, persistNow: true);

        if (!cancelled) return true;

        await Send(player, IdleShipUpdate(cmd.ShipIndex),
            $"0x02c9 village ShipUpdate(ship={cmd.ShipIndex}, cancelled)");
        await host.SyncFullVillageStateAsync(player);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x0b</c>: RerollPortQuota (15,000 gold; blocked by active shipments
    /// to this port or unclaimed rewards from it).</summary>
    public async Task<bool> HandleRerollPortQuotaAsync(Player player, InstanceVillage.RerollPortQuotaCommand cmd)
    {
        OperationsData.EnsureLoaded();
        if (cmd.PortRow < 1 || cmd.PortRow > OperationsData.PortCount) return true;

        var (account, league) = VillageStore.ScopeOf(player);
        List<VillageStore.PortQuotaRow>? newQuotas = null;
        uint? playerGoldAfter = null;
        string? refusal = null;

        var (key, entry) = RentTownShipping(account, league);
        var reservation = TryReserveTownShipping(entry);
        if (reservation is null)
        {
            ReturnTownShipping(key, entry);
            if (player.Commands is { } busyCommands)
                await busyCommands.Reply("Cannot reroll port quotas while a shipment is being finalized.");
            return true;
        }
        try
        {
            host.WithTownTransaction(account, league, () =>
            {
                var snapshot = host.ReadSnapshot(account, league);
                if (snapshot is not null)
                {
                    if (snapshot.Ships.Any(s => s.PortId == cmd.PortRow
                        && s.State is ShipStateSailing or ShipStateResolving))
                    {
                        refusal = "Cannot reroll port quotas while a ship is en route to that port.";
                        return;
                    }
                    if (snapshot.Ships.Any(s => s.PortId == cmd.PortRow && s.State == ShipStateReturned
                        && snapshot.RewardItems.Any(r => r.SourceKind == VillageRewardsService.SourceShipping
                            && r.SourceIndex == s.ShipIndex)))
                    {
                        refusal = "Cannot reroll Favoured Resources while you have unclaimed rewards from this port.";
                        return;
                    }
                }

                if (!host.TrySpendPlayerOrTreasuryGoldInTransaction(player, OperationsData.QuotaRerollCost, out playerGoldAfter))
                {
                    refusal = $"Need {OperationsData.QuotaRerollCost:N0} gold to reroll port quotas.";
                    return;
                }

                newQuotas = host.MutateSnapshot(account, league, snap =>
                {
                    int seed = unchecked((int)(snap.Town.ShippingSeed ^ (cmd.PortRow * 7919) ^ host.ClockUtcSeconds));
                    var generated = GeneratePortQuotas(cmd.PortRow, new Random(seed));
                    var all = snap.PortQuotas.Where(q => q.PortId != cmd.PortRow).Concat(generated)
                        .OrderBy(q => q.PortId).ThenBy(q => q.QuotaIndex).ToList();
                    return (snap with
                    {
                        Town = snap.Town with { ShippingSeed = snap.Town.ShippingSeed + 1 },
                        PortQuotas = all,
                    }, generated);
                }, persistNow: true);
            });
        }
        finally
        {
            ReleaseTownShipping(entry, reservation);
            ReturnTownShipping(key, entry);
        }

        if (refusal is not null || newQuotas is null)
        {
            if (refusal is not null && player.Commands is { } cmds) await cmds.Reply(refusal);
            return true;
        }

        if (playerGoldAfter is uint after)
            await Send(player, InstanceEntities.Gold(after), $"0x02aa Kingsmarch port quota reroll (-{OperationsData.QuotaRerollCost}g, now {after}g)");
        await Send(player, InstanceVillage.PortQuotas((byte)(cmd.PortRow - 1), BuildQuotaWireSlots(newQuotas)),
            $"0x02c9 village PortQuotas(portIdx={cmd.PortRow - 1}, rerolled)");
        await host.SyncFullVillageStateAsync(player);
        return true;
    }

    readonly ConcurrentDictionary<(string Account, string League, int ShipIndex), WeakReference<InstanceState>>
        _piratePortalInstances = new();

    public static string PiratePortalKey(string account, string league, int shipIdx) =>
        $"settlers.pirate.portal.{account}\0{league}\0{shipIdx}";

    void ClearPiratePortalGuard(Player player, string account, string league, int shipIdx)
    {
        string portalKey = PiratePortalKey(account, league, shipIdx);
        player.Instance?.ContentState.TryRemove(portalKey, out _);
        if (_piratePortalInstances.TryRemove((account, league, shipIdx), out var hubRef)
            && hubRef.TryGetTarget(out var hubInstance))
            hubInstance.ContentState.TryRemove(portalKey, out _);
    }

    /// <summary>Clears stale pirate rescue portal guards for this player's scope on a Kingsmarch hub.</summary>
    public void ReconcilePortalGuards(Player player)
    {
        if (player.Instance is not { } inst) return;
        var (account, league) = VillageStore.ScopeOf(player);
        var snap = host.ReadSnapshot(account, league);
        for (int i = 0; i < OperationsData.ShipCount; i++)
        {
            bool commandeered = snap?.Ships.Any(s =>
                s.ShipIndex == i && s.BossPending && s.State == ShipStateCommandeered) == true;
            if (!commandeered)
            {
                inst.ContentState.TryRemove(PiratePortalKey(account, league, i), out _);
                if (_piratePortalInstances.TryGetValue((account, league, i), out var hubRef)
                    && (!hubRef.TryGetTarget(out var hub) || ReferenceEquals(hub, inst)))
                    _piratePortalInstances.TryRemove((account, league, i), out _);
            }
        }
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x08</c>: RescueCommandeeredShip (opens Sailor's Folly portal to Admiral Valerius).</summary>
    public async Task<bool> HandleRescueShipAsync(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        int shipIdx = FindCommandeeredShip(account, league);
        if (shipIdx < 0) return true;
        // Guard against spawning multiple rescue portals for the same kidnapping in one Kingsmarch instance.
        var startInstance = player.Instance;
        if (startInstance is null) return true;
        string portalKey = PiratePortalKey(account, league, shipIdx);
        if (!startInstance.ContentState.TryAdd(portalKey, "open")) return true;
        bool opened = false;
        try
        {
            opened = await host.OpenPirateBossPortalAsync(player, shipIdx);
            if (opened)
                _piratePortalInstances[(account, league, shipIdx)] =
                    new WeakReference<InstanceState>(startInstance);
        }
        finally
        {
            if (!opened)
                startInstance.ContentState.TryRemove(portalKey, out _);
        }
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x09</c>: PayShipRansom (<c>RansomCost = 50,000</c> gold, atomic with ship release).</summary>
    public async Task<bool> HandlePayShipRansomAsync(Player player)
    {
        OperationsData.EnsureLoaded();
        var (account, league) = VillageStore.ScopeOf(player);
        int shipIdx = FindCommandeeredShip(account, league);
        if (shipIdx < 0) return true;

        bool insufficientGold = false;
        uint? playerGoldAfter = null;
        await CompleteCommandeeredShipAsync(player, shipIdx, rescueBonus: false, payRansom: true,
            onInsufficientGold: () => insufficientGold = true,
            onPlayerGoldSpent: left => playerGoldAfter = left);

        if (insufficientGold)
        {
            if (player.Commands is { } cmds) await cmds.Reply($"Need {OperationsData.RansomCost:N0} gold to ransom the commandeered ship.");
            return true;
        }
        if (playerGoldAfter is uint after)
            await Send(player, InstanceEntities.Gold(after), $"0x02aa Kingsmarch ship ransom (-{OperationsData.RansomCost}g, now {after}g)");
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x0a</c>: AbandonCommandeeredShip (loses crew and shipment).</summary>
    public async Task<bool> HandleAbandonShipAsync(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        int shipIdx = FindCommandeeredShip(account, league);
        if (shipIdx < 0) return true;

        await host.LoseAllWorkersOnJobAsync(player, account, league,
            (byte)(OperationsData.JobShippingFirst + shipIdx),
            (byte)(OperationsData.JobLostAtSeaFirst + shipIdx));

        host.MutateSnapshot(account, league, snap =>
        {
            var ships = snap.Ships.Where(s => s.ShipIndex != shipIdx).ToList();
            ships.Add(new VillageStore.ShipRow(shipIdx, ShipStateIdle, 0, 0, 0, 0, 0,
                SerializeCargoBlob(new uint[OperationsData.ExportCount], 0, 0), "[]", 0, 0, false));
            ships.Sort((a, b) => a.ShipIndex.CompareTo(b.ShipIndex));
            return (snap with { Ships = ships }, true);
        }, persistNow: true);

        ClearPiratePortalGuard(player, account, league, shipIdx);
        await Send(player, IdleShipUpdate((byte)shipIdx),
            $"0x02c9 village ShipUpdate(ship={shipIdx}, abandoned)");
        await host.SyncFullVillageStateAsync(player);
        return true;
    }

    /// <summary>Called when Admiral Valerius is defeated in Sailor's Folly — rescues crew, frees ship, and delivers bonus rewards.</summary>
    public async Task ResolvePirateRescueAsync(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        int shipIdx = FindCommandeeredShip(account, league);
        if (shipIdx < 0) return;
        await CompleteCommandeeredShipAsync(player, shipIdx, rescueBonus: true);
    }

    /// <summary>Atomically claims arrived voyages (strictly via funded progress, never free wall-clock time at 0 treasury)
    /// and resolves failures, ambushes, quotas, and rewards (never double-resolves).</summary>
    public async Task<bool> TickAsync(Player player, double elapsedSeconds)
    {
        OperationsData.EnsureLoaded();
        var (account, league) = VillageStore.ScopeOf(player);
        long now = host.ClockUtcSeconds;

        if (host.UsesAuthoritativeClock)
        {
            host.SimulateToNow(account, league);
        }
        else if (host.Settings.GoldBurnRateMultiplier > 0 && host.GetTreasuryGold(account, league) == 0)
        {
            return false;
        }

        // Atomically advance standalone ships (or inspect authoritative funded progress) and transition
        // arrived Sailing ships -> ShipStateResolving inside one lock so concurrent ticks cannot double-award.
        var (arrived, advanced) = host.MutateSnapshot<(List<VillageStore.ShipRow> Due, bool Advanced)>(account, league, snap =>
        {
            var due = new List<VillageStore.ShipRow>();
            List<VillageStore.ShipRow>? nextShips = null;
            bool anyAdvanced = false;

            for (int i = 0; i < snap.Ships.Count; i++)
            {
                var s = snap.Ships[i];
                if (s.State != ShipStateSailing) continue;

                var (exports, elapsedProg, totalProg, elapsedSecOpt) = ParseCargoBlob(s.CargoJson);
                long totalSec = Math.Max(1L, s.ArrivalUtc > s.DepartedUtc ? s.ArrivalUtc - s.DepartedUtc : 1L);
                uint target = totalProg > 0 ? totalProg : ComputeTravelTime(s.PortId, 0, 1.0).ProgressTarget;
                double elapsedSec = elapsedSecOpt ?? (totalProg > 0
                    ? Math.Clamp((double)elapsedProg / totalProg * totalSec, 0.0, totalSec)
                    : 0.0);

                if (!host.UsesAuthoritativeClock && elapsedSeconds > 0)
                {
                    double nextSec = Math.Min(totalSec, elapsedSec + elapsedSeconds);
                    uint nextProg = (uint)Math.Clamp((long)Math.Round(target * (nextSec / totalSec)), 0, target);
                    if (nextSec >= totalSec - 1e-6)
                    {
                        nextSec = totalSec;
                        nextProg = target;
                    }
                    elapsedSec = nextSec;
                    elapsedProg = nextProg;
                    totalProg = target;
                    s = s with { CargoJson = SerializeCargoBlob(exports, nextProg, target, nextSec) };
                    nextShips ??= snap.Ships.ToList();
                    nextShips[i] = s;
                    anyAdvanced = true;
                }

                bool completed = (totalProg > 0 && elapsedProg >= totalProg)
                    || (s.ArrivalUtc > s.DepartedUtc && elapsedSec >= totalSec - 1e-6);
                if (!completed) continue;

                due.Add(s);
                nextShips ??= snap.Ships.ToList();
                nextShips[i] = s with { State = ShipStateResolving };
            }

            if (nextShips is null) return (null, (due, false));
            return (snap with { Ships = nextShips }, (due, anyAdvanced));
        }, persistNow: false);

        if (arrived.Count == 0) return advanced;

        foreach (var ship in arrived)
        {
            try
            {
                await ResolveArrivedShipAsync(player, account, league, ship, now);
            }
            catch
            {
                // Restore every still-resolving due ship, not just the failing one: the initial scan marked all due
                // rows Resolving, so leaving the remaining ones stranded would lose them.
                var dueByIndex = arrived.GroupBy(s => s.ShipIndex).ToDictionary(g => g.Key, g => g.First());
                host.MutateSnapshot(account, league, snap =>
                {
                    var nextShips = snap.Ships.Select(s => s.State == ShipStateResolving
                        && dueByIndex.TryGetValue(s.ShipIndex, out var original) ? original : s).ToList();
                    return (snap with { Ships = nextShips }, true);
                }, persistNow: false);
                throw;
            }
        }

        return true;
    }

    async Task ResolveArrivedShipAsync(Player player, string account, string league, VillageStore.ShipRow ship, long now)
    {
        var settings = host.Settings;
        var rng = Random.Shared;
        uint[] cargo = ParseCargo(ship.CargoJson);

        // 1. Check Pirate Commandeering (Row 1 ShipCommandeered) — only if no other ship is already commandeered.
        bool anotherCommandeered = FindCommandeeredShip(account, league) >= 0;
        double ambushChance = settings.BossAmbushChanceMultiplier <= 0 || anotherCommandeered
            ? 0.0
            : Math.Clamp((0.02 + ship.RiskPercent * 0.0025) * settings.BossAmbushChanceMultiplier, 0.0, 0.85);

        if (ambushChance > 0 && rng.NextDouble() < ambushChance)
        {
            var (target, _) = ComputeTravelTime(ship.PortId, 0, 1.0);
            host.MutateSnapshot(account, league, snap =>
            {
                var ships = snap.Ships.Where(s => s.ShipIndex != ship.ShipIndex).ToList();
                ships.Add(ship with
                {
                    State = ShipStateCommandeered,
                    EventId = 1,
                    RansomGold = OperationsData.RansomCost,
                    BossPending = true,
                    CargoJson = SerializeCargoBlob(cargo, target, target),
                });
                ships.Sort((a, b) => a.ShipIndex.CompareTo(b.ShipIndex));
                return (snap with { Ships = ships }, true);
            }, persistNow: true);

            if (OperationsSubsystem.IsVillageArea(player))
                await Send(player, InstanceVillage.ShipUpdate((byte)ship.ShipIndex, (byte)ship.PortId, 1, cargo),
                    $"0x02c9 village ShipUpdate(ship={ship.ShipIndex}, commandeered)");
            await Send(player,
                InstanceVillage.ToastNotificationA(
                    (byte)InstanceVillage.ToastKind.ShipCommandeered, (byte)ship.ShipIndex, 1),
                "0x02c9 village ToastNotificationA(ShipCommandeered)");
            return;
        }

        // 2. Roll failure risk against VillageShippingFailures rows 2..20 (CRITICAL: Resource indexes VillageExports 0..15).
        int failureRow = 0;
        double rewardMultiplier = 1.0;

        if (ship.RiskPercent > 0 && rng.Next(100) < ship.RiskPercent)
        {
            var eligible = new List<OperationsData.ShippingFailure>();
            for (int r = 2; r < OperationsData.Failures.Length; r++)
            {
                var f = OperationsData.Failures[r];
                if (f.ExportIndices.Length > 0)
                {
                    bool hasMatchingCargo = false;
                    foreach (int expIdx in f.ExportIndices)
                        if (expIdx >= 0 && expIdx < cargo.Length && cargo[expIdx] > 0) { hasMatchingCargo = true; break; }
                    if (!hasMatchingCargo) continue;
                }
                eligible.Add(f);
            }

            if (eligible.Count > 0)
            {
                var failure = eligible[rng.Next(eligible.Count)];
                failureRow = failure.Row;

                // Row 18: ShipmentDelayed100% — extend voyage and keep sailing (requiring additional funded time)!
                if (failure.DelayPercent > 0)
                {
                    long origDur = Math.Max(60, ship.ArrivalUtc - ship.DepartedUtc);
                    long extra = Math.Max(30, origDur * failure.DelayPercent / 100);
                    long newTotalDur = origDur + extra;
                    var (target, _) = ComputeTravelTime(ship.PortId, 0, 1.0);
                    uint delayedElapsedProg = (uint)Math.Clamp((long)Math.Round(target * (origDur / (double)newTotalDur)), 0, target - 1);
                    host.MutateSnapshot(account, league, snap =>
                    {
                        var ships = snap.Ships.Where(s => s.ShipIndex != ship.ShipIndex).ToList();
                        ships.Add(ship with
                        {
                            State = ShipStateSailing,
                            ArrivalUtc = ship.DepartedUtc + newTotalDur,
                            CargoJson = SerializeCargoBlob(cargo, delayedElapsedProg, target, origDur),
                            EventId = failure.Row,
                            RiskPercent = 0, // Do not re-roll failure after delay
                        });
                        ships.Sort((a, b) => a.ShipIndex.CompareTo(b.ShipIndex));
                        return (snap with { Ships = ships }, true);
                    }, persistNow: true);

                    if (OperationsSubsystem.IsVillageArea(player))
                        await Send(player, InstanceVillage.ShipUpdate((byte)ship.ShipIndex, (byte)ship.PortId, (byte)failure.Row, cargo),
                            $"0x02c9 village ShipUpdate(ship={ship.ShipIndex}, delayed +{extra}s)");
                    return;
                }

                if (failure.ResourceLostPercent > 0)
                {
                    if (failure.ExportIndices.Length > 0)
                    {
                        foreach (int expIdx in failure.ExportIndices)
                            if (expIdx >= 0 && expIdx < cargo.Length)
                                cargo[expIdx] = (uint)(cargo[expIdx] * (100L - failure.ResourceLostPercent) / 100L);
                    }
                    else
                    {
                        for (int i = 0; i < cargo.Length; i++)
                            cargo[i] = (uint)(cargo[i] * (100L - failure.ResourceLostPercent) / 100L);
                    }
                }

                if (failure.PortBonusLostPercent > 0)
                    rewardMultiplier *= Math.Max(0.0, (100 - failure.PortBonusLostPercent) / 100.0);

                if (failure.CrewMembersLost > 0)
                {
                    var crew = host.GetWorkersForJob(account, league, (byte)(OperationsData.JobShippingFirst + ship.ShipIndex)).ToList();
                    for (int k = 0; k < failure.CrewMembersLost && crew.Count > 0; k++)
                    {
                        int pickIdx = rng.Next(crew.Count);
                        var victim = crew[pickIdx];
                        crew.RemoveAt(pickIdx);
                        await host.KillWorkerAsync(player, account, league, victim.WorkerId,
                            (byte)(OperationsData.JobLostAtSeaFirst + ship.ShipIndex));
                    }
                }
            }
        }

        await FinalizeShipmentRewardsAsync(player, account, league, ship, cargo, failureRow, rewardMultiplier);
    }

    sealed record CommittedShipmentResult(
        VillageStore.ShipRow Ship,
        bool HasRewards,
        byte WirePort,
        uint[] WireCargo,
        int FailureRow,
        List<VillageStore.PortQuotaRow>? UpdatedQuotas);

    bool CanAffordRansom(Player player, string account, string league)
    {
        uint cost = OperationsData.RansomCost;
        return cost == 0 || PersonalStashOf(player).Gold >= cost || host.GetTreasuryGold(account, league) >= cost;
    }

    async Task<bool> CompleteCommandeeredShipAsync(
        Player player,
        int shipIdx,
        bool rescueBonus,
        bool payRansom = false,
        Action? onInsufficientGold = null,
        Action<uint>? onPlayerGoldSpent = null)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        double rewardMultiplier = rescueBonus ? 1.35 : 1.0;
        var (townKey, entry) = RentTownShipping(account, league);
        TaskCompletionSource? reservation = null;
        try
        {
            reservation = await ReserveTownShippingAsync(entry);
            // Validate the ransom before rolling rewards or running RewardPool callbacks: a rejected payment must not
            // consume RNG or trigger mod side effects.
            if (payRansom && !CanAffordRansom(player, account, league))
            {
                onInsufficientGold?.Invoke();
                return false;
            }
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var previewShip = host.ReadSnapshot(account, league)?.Ships
                    .FirstOrDefault(s => s.ShipIndex == shipIdx && s.BossPending && s.State == ShipStateCommandeered);
                if (previewShip is null) return false;
                uint[] cargo = ParseCargo(previewShip.CargoJson);
                var plan = PlanShipmentRewards(player, account, league, previewShip, cargo, rewardMultiplier);
                if (plan is null) return false;
                // Preflight before callbacks: a stale plan is discarded without running RewardPool consumers.
                var currentShip = host.ReadSnapshot(account, league)?.Ships
                    .FirstOrDefault(s => s.ShipIndex == shipIdx && s.BossPending && s.State == ShipStateCommandeered);
                if (currentShip is null || currentShip.PortId != previewShip.PortId || currentShip.CargoJson != previewShip.CargoJson
                    || !QuotaStateMatches(account, league, previewShip.PortId, plan.QuotaKey)) continue;

                // No town lock is held here; external RewardPool listeners may re-enter short town operations.
                if (plan.PoolRoll is { } poolRoll) GameEvents.RunRewardPool(poolRoll);
                CommittedShipmentResult? committed = null;
                uint? goldSpentAfter = null;
                bool lackedGold = false;
                bool stale = false;
                host.WithTownTransaction(account, league, () =>
                {
                    var found = host.ReadSnapshot(account, league)?.Ships
                        .FirstOrDefault(s => s.ShipIndex == shipIdx && s.BossPending && s.State == ShipStateCommandeered);
                    if (found is null) return;
                    if (found.PortId != previewShip.PortId || found.CargoJson != previewShip.CargoJson
                        || !QuotaStateMatches(account, league, found.PortId, plan.QuotaKey))
                    {
                        stale = true;
                        return;
                    }
                    if (payRansom && !host.TrySpendPlayerOrTreasuryGoldInTransaction(player, OperationsData.RansomCost, out goldSpentAfter))
                    {
                        lackedGold = true;
                        return;
                    }

                    uint[] liveCargo = ParseCargo(found.CargoJson);
                    committed = CommitShipmentRewardsInTransaction(player, account, league, found, liveCargo, failureRow: 0,
                        rewardMultiplier, plan.Rewards);
                });

                // The plan's callbacks already ran once; do not re-run them for a discarded attempt.
                if (stale) return false;
                if (lackedGold) { onInsufficientGold?.Invoke(); return false; }
                if (committed is null) return false;
                // Release the town reservation before network output: only planning/callbacks/commit were serialized.
                ReleaseTownShipping(entry, reservation);
                reservation = null;
                if (goldSpentAfter is uint left) onPlayerGoldSpent?.Invoke(left);
                ClearPiratePortalGuard(player, account, league, shipIdx);
                if (rescueBonus)
                    await Send(player,
                        InstanceVillage.ToastNotificationA(
                            (byte)InstanceVillage.ToastKind.RescuedShip, (byte)shipIdx, 0),
                        "0x02c9 village ToastNotificationA(RescuedShip)");
                await SendFinalizedShipmentAsync(player, committed);
                return true;
            }
            return false;
        }
        finally
        {
            if (reservation is not null) ReleaseTownShipping(entry, reservation);
            ReturnTownShipping(townKey, entry);
        }
    }

    async Task FinalizeShipmentRewardsAsync(
        Player player,
        string account,
        string league,
        VillageStore.ShipRow ship,
        uint[] survivingCargo,
        int failureRow,
        double rewardMultiplier)
    {
        var (townKey, entry) = RentTownShipping(account, league);
        TaskCompletionSource? reservation = null;
        try
        {
            reservation = await ReserveTownShippingAsync(entry);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var plan = PlanShipmentRewards(player, account, league, ship, survivingCargo, rewardMultiplier);
                if (plan is null) return;
                if (!QuotaStateMatches(account, league, ship.PortId, plan.QuotaKey)) continue;
                // No town lock is held here; external RewardPool listeners may re-enter short town operations.
                if (plan.PoolRoll is { } poolRoll) GameEvents.RunRewardPool(poolRoll);
                CommittedShipmentResult? committed = null;
                bool stale = false;
                host.WithTownTransaction(account, league, () =>
                {
                    if (!QuotaStateMatches(account, league, ship.PortId, plan.QuotaKey))
                    {
                        stale = true;
                        return;
                    }
                    committed = CommitShipmentRewardsInTransaction(player, account, league, ship, survivingCargo, failureRow,
                        rewardMultiplier, plan.Rewards);
                });
                // The plan's callbacks already ran once; do not roll/run them again for a stale transaction.
                if (stale) throw new InvalidOperationException("Shipping quotas changed while finalizing a shipment.");
                if (committed is null) return;
                // Release before network output; competing finalizers wait only for plan/callback/commit.
                ReleaseTownShipping(entry, reservation);
                reservation = null;
                await SendFinalizedShipmentAsync(player, committed);
                return;
            }
            throw new InvalidOperationException("Shipping quotas changed repeatedly while finalizing a shipment.");
        }
        finally
        {
            if (reservation is not null) ReleaseTownShipping(entry, reservation);
            ReturnTownShipping(townKey, entry);
        }
    }

    sealed record ShipmentRewardPlan(string QuotaKey, List<Item> Rewards, RewardPoolRoll? PoolRoll);

    /// <summary>Rolls the shipment's rewards outside every town lock and SQLite transaction and returns the deferred
    /// external RewardPool callback. The caller validates/preflights the plan, invokes that callback once, then commits.</summary>
    ShipmentRewardPlan? PlanShipmentRewards(Player player, string account, string league,
        VillageStore.ShipRow ship, uint[] cargo, double rewardMultiplier)
    {
        var snapshot = SnapshotOf(account, league);
        if (snapshot is null) return null;
        var ensured = EnsurePortQuotas(snapshot);
        string quotaKey = PortQuotaKey(ensured, ship.PortId);
        var portQuotas = ensured.PortQuotas.Where(q => q.PortId == ship.PortId).OrderBy(q => q.QuotaIndex).ToList();
        var step = QuotaProgressStep(portQuotas, cargo);
        double quotaBonusMult = step.Changed ? step.Bonus : 1.0;
        bool quotaCompleted = step.Changed && step.QuotaCompleted;
        var (_, dustMult, survivingValue) = ComputeShipmentValue(cargo);
        double finalValue = survivingValue * rewardMultiplier * quotaBonusMult * Math.Max(0.0, host.Settings.ShippingRewardMultiplier);
        var rewards = new List<Item>();
        RewardPoolRoll? poolRoll = null;
        if (finalValue > 0)
        {
            rewards.AddRange(GenerateShipmentRewards(player, ship.PortId, cargo, finalValue, dustMult,
                quotaBonusMult > 1.0, Random.Shared));
            poolRoll = AddSpecialShippingRewards(player, ship.PortId, quotaCompleted, rewards);
        }
        return new(quotaKey, rewards, poolRoll);
    }

    VillageStore.TownSnapshot? SnapshotOf(string account, string league) =>
        host.ReadSnapshot(account, league)
        ?? host.MutateSnapshot<VillageStore.TownSnapshot>(account, league, snap => (null, snap), persistNow: false);

    bool QuotaStateMatches(string account, string league, int portRow, string expectedKey)
    {
        var snapshot = SnapshotOf(account, league);
        return snapshot is not null && PortQuotaKey(EnsurePortQuotas(snapshot), portRow) == expectedKey;
    }

    static string PortQuotaKey(VillageStore.TownSnapshot snapshot, int portRow) =>
        string.Join("|", snapshot.PortQuotas.Where(q => q.PortId == portRow).OrderBy(q => q.QuotaIndex)
            .Select(q => $"{q.QuotaIndex}:{q.ResourceId}:{q.RequiredAmount}:{q.FulfilledAmount}:{q.BonusPercent}"));

    CommittedShipmentResult CommitShipmentRewardsInTransaction(
        Player player,
        string account,
        string league,
        VillageStore.ShipRow ship,
        uint[] survivingCargo,
        int failureRow,
        double rewardMultiplier,
        List<Item> rolledRewards)
    {
        var (_, dustMult, survivingValue) = ComputeShipmentValue(survivingCargo);
        var (quotaBonusMult, updatedQuotas, _) = ApplyQuotaProgress(account, league, ship.PortId, survivingCargo);

        double finalValue = survivingValue * rewardMultiplier * quotaBonusMult * Math.Max(0.0, host.Settings.ShippingRewardMultiplier);
        if (finalValue > 0)
            OperationsSubsystem.Rewards.AddRewards(account, league, VillageRewardsService.SourceShipping, ship.ShipIndex,
                rolledRewards, ItemsFor(player).Mods);

        bool hasRewards = OperationsSubsystem.Rewards.HasAnyRewards(account, league, VillageRewardsService.SourceShipping, ship.ShipIndex);
        var (target, _) = ComputeTravelTime(ship.PortId, 0, 1.0);
        uint[] wireCargo = hasRewards ? survivingCargo : new uint[OperationsData.ExportCount];
        byte wirePort = hasRewards && ship.PortId is >= 1 and <= OperationsData.PortCount
            ? (byte)ship.PortId
            : (byte)0;

        host.MutateSnapshot(account, league, snap =>
        {
            var ships = snap.Ships.Where(s => s.ShipIndex != ship.ShipIndex).ToList();
            if (hasRewards)
            {
                ships.Add(new VillageStore.ShipRow(
                    ship.ShipIndex, ShipStateReturned, ship.PortId,
                    ship.DepartedUtc, ship.ArrivalUtc, ship.RiskPercent, ship.ShipmentValue,
                    SerializeCargoBlob(survivingCargo, target, target), "[]", failureRow, 0, false));
            }
            else
            {
                ships.Add(new VillageStore.ShipRow(ship.ShipIndex, ShipStateIdle, 0, 0, 0, 0, 0,
                    SerializeCargoBlob(new uint[OperationsData.ExportCount], 0, 0), "[]", failureRow, 0, false));
            }
            ships.Sort((a, b) => a.ShipIndex.CompareTo(b.ShipIndex));
            return (snap with { Ships = ships }, true);
        }, persistNow: true);

        return new CommittedShipmentResult(ship, hasRewards, wirePort, wireCargo, failureRow, updatedQuotas);
    }

    async Task SendFinalizedShipmentAsync(Player player, CommittedShipmentResult result)
    {
        if (OperationsSubsystem.IsVillageArea(player))
        {
            await SendFinalizedShipmentToAsync(player, result);
            return;
        }
        await host.SyncFullVillageStateAsync(player);
        var (account, league) = VillageStore.ScopeOf(player);
        foreach (var peer in Town.VillageTownService.OnlinePlayersInScope(Town.TownScope.Of(account, league)))
        {
            if (ReferenceEquals(peer, player) || peer.Closed || peer.LeavingArea
                || !OperationsSubsystem.IsVillageArea(peer))
                continue;
            try
            {
                await SendFinalizedShipmentToAsync(peer, result);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }
    }

    async Task SendFinalizedShipmentToAsync(Player player, CommittedShipmentResult result)
    {
        byte wireFail = result.FailureRow > 0 ? (byte)result.FailureRow : InstanceVillage.NoneRow;
        string shipState = result.HasRewards ? "returned-rewards" : "idle";
        string shipLog = $"0x02c9 village ShipUpdate(ship={result.Ship.ShipIndex}, {shipState}, " +
            $"port={result.WirePort}, fail={wireFail})";
        await Send(player,
            InstanceVillage.ShipUpdate((byte)result.Ship.ShipIndex, result.WirePort, wireFail, result.WireCargo),
            shipLog);
        if (result.UpdatedQuotas is not null && result.Ship.PortId is >= 1 and <= OperationsData.PortCount)
        {
            await Send(player,
                InstanceVillage.PortQuotas((byte)(result.Ship.PortId - 1), BuildQuotaWireSlots(result.UpdatedQuotas)),
                $"0x02c9 village PortQuotas(portIdx={result.Ship.PortId - 1}, updated)");
        }
        await host.SyncFullVillageStateAsync(player);
        await OperationsSubsystem.Rewards.SyncRewardVisibilityAsync(player);
    }

    /// <summary>Called when the last shipping reward item for <paramref name="shipIndex"/> is claimed or discarded — returns the ship to Docked/Idle.</summary>
    public async Task OnRewardsEmptiedAsync(Player player, int shipIndex)
    {
        if (shipIndex < 0 || shipIndex >= OperationsData.ShipCount) return;
        var (account, league) = VillageStore.ScopeOf(player);
        bool cleared = host.MutateSnapshot(account, league, snap =>
        {
            var existing = snap.Ships.FirstOrDefault(s => s.ShipIndex == shipIndex);
            if (existing is null || existing.State != ShipStateReturned) return (null, false);
            var ships = snap.Ships.Where(s => s.ShipIndex != shipIndex).ToList();
            ships.Add(new VillageStore.ShipRow(shipIndex, ShipStateIdle, 0, 0, 0, 0, 0,
                SerializeCargoBlob(new uint[OperationsData.ExportCount], 0, 0), "[]", 0, 0, false));
            ships.Sort((a, b) => a.ShipIndex.CompareTo(b.ShipIndex));
            return (snap with { Ships = ships }, true);
        }, persistNow: true);

        if (cleared && OperationsSubsystem.IsVillageArea(player))
        {
            await Send(player, IdleShipUpdate((byte)shipIndex),
                $"0x02c9 village ShipUpdate(ship={shipIndex}, idle-after-claim)");
            await host.SyncFullVillageStateAsync(player);
        }
    }

    static (double Bonus, bool QuotaCompleted, bool Changed, List<VillageStore.PortQuotaRow> PortQuotas) QuotaProgressStep(
        IReadOnlyList<VillageStore.PortQuotaRow> portQuotas, uint[] cargo)
    {
        if (portQuotas.Count == 0) return (1.0, false, false, []);
        double bonus = 1.0;
        bool changed = false;
        bool quotaCompleted = false;
        var nextPortQuotas = new List<VillageStore.PortQuotaRow>(portQuotas.Count);
        foreach (var q in portQuotas)
        {
            int expIdx = q.ResourceId;
            uint shipped = expIdx >= 0 && expIdx < cargo.Length ? cargo[expIdx] : 0u;
            long prev = q.FulfilledAmount;
            long now = Math.Min(q.RequiredAmount, prev + shipped);
            if (now > prev)
            {
                changed = true;
                double quotaEff = (100.0 + OperationsData.PortQuotaEffectivenessPct) / 100.0;
                double frac = q.RequiredAmount > 0 ? (now - prev) / (double)q.RequiredAmount : 0;
                bonus += frac * (q.BonusPercent / 100.0) * quotaEff;
            }
            nextPortQuotas.Add(q with { FulfilledAmount = now });
        }
        if (nextPortQuotas.All(q => q.RequiredAmount > 0 && q.FulfilledAmount >= q.RequiredAmount))
        {
            bonus += 0.25;
            quotaCompleted = true;
            changed = true;
        }
        return (bonus, quotaCompleted, changed, nextPortQuotas);
    }

    (double BonusMultiplier, List<VillageStore.PortQuotaRow>? UpdatedQuotas, bool QuotaCompleted) ApplyQuotaProgress(
        string account, string league, int portRow, uint[] cargo)
    {
        if (portRow < 1 || portRow > OperationsData.PortCount) return (1.0, null, false);
        return host.MutateSnapshot<(double, List<VillageStore.PortQuotaRow>?, bool)>(account, league, snap =>
        {
            var ensured = EnsurePortQuotas(snap);
            var portQuotas = ensured.PortQuotas.Where(q => q.PortId == portRow).OrderBy(q => q.QuotaIndex).ToList();
            if (portQuotas.Count == 0) return (ReferenceEquals(ensured, snap) ? null : ensured, (1.0, null, false));

            var step = QuotaProgressStep(portQuotas, cargo);
            if (!step.Changed) return (ReferenceEquals(ensured, snap) ? null : ensured, (1.0, null, false));

            var nextPortQuotas = step.PortQuotas;
            if (step.QuotaCompleted)
            {
                int seed = unchecked((int)(ensured.Town.ShippingSeed ^ (portRow * 3571) ^ DateTimeOffset.UtcNow.Ticks));
                nextPortQuotas = GeneratePortQuotas(portRow, new Random(seed));
            }

            var all = ensured.PortQuotas.Where(q => q.PortId != portRow).Concat(nextPortQuotas)
                .OrderBy(q => q.PortId).ThenBy(q => q.QuotaIndex).ToList();
            var next = ensured with
            {
                Town = ensured.Town with { ShippingSeed = ensured.Town.ShippingSeed + 1 },
                PortQuotas = all,
            };
            return (next, (step.Bonus, nextPortQuotas, step.QuotaCompleted));
        }, persistNow: true);
    }

    const string SpecialShippingPool = "settlers_shipping_special_uniques";

    /// <summary>Special shipping rewards in world.db <c>drop_reward_pools</c> (pool id
    /// <c>settlers_shipping_special_uniques</c>): stock rows are port quota rewards, Tawhoa's Felling and
    /// Kaom's Command from Ngakanu and Te Onui, Ynda's Stand and Cadigan's Authority from Riben Fell, Pondium and Kalguur.
    /// Optional custom policies are contributed by mods through
    /// <c>GameEvents.RewardPool</c> outside town locks/transactions. The row notes carry <c>ports=...</c>
    /// (VillageShippingPorts Ids) and optional <c>quota=1</c>; the Weight is a percent chance: the wiki's samples for the
    /// Kalguuran ports, the item's unchanged global weight for the Karui ones (no rate is published).</summary>
    static RewardPoolRoll AddSpecialShippingRewards(Player player, int portRow, bool quotaCompleted, List<Item> rewards)
    {
        var port = portRow >= 1 && portRow < OperationsData.Ports.Length ? OperationsData.Ports[portRow] : OperationsData.Ports[1];
        var rows = LootConstants.RewardPool(SpecialShippingPool);
        if (rows is not null)
        {
            var uniques = UniquesFor(player);
            var catalog = ItemsFor(player);
            var rng = AreaRng(player);
            int itemLevel = Math.Clamp(Math.Max(75, (int)player.Pools.Level + 2), 68, 86);
            foreach (var row in rows)
            {
                if (player.Pools.Level < row.MinLevel) continue;
                bool needsQuota = false;
                string? ports = null;
                foreach (string part in (row.Notes ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (part.StartsWith("ports=", StringComparison.Ordinal)) ports = part[6..];
                    else if (part.Equals("quota=1", StringComparison.Ordinal)) needsQuota = true;
                }
                if (needsQuota && !quotaCompleted) continue;
                if (ports is not null && !ports.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Any(id => id.Equals(port.Id, StringComparison.Ordinal))) continue;
                if (rng.NextDouble() * 100.0 >= row.Weight) continue;
                if (uniques.Find(row.EntryId) is not { } def) continue;
                if (uniques.Create(def with { ItemLevel = (byte)itemLevel }, rng) is { } uniqueItem
                    && catalog.ByHash(uniqueItem.TypeHash) is { Supported: true })
                    rewards.Add(uniqueItem with { ItemLevel = (byte)itemLevel, Identified = true });
            }
        }
        return new RewardPoolRoll(player, SpecialShippingPool, rewards, new Dictionary<string, string>
        {
            ["port"] = port.Id,
            ["quota"] = quotaCompleted ? "1" : "0",
        });
    }

    static List<Item> GenerateShipmentRewards(
        Player player,
        int portRow,
        uint[] cargo,
        double effectiveValue,
        double dustMult,
        bool hadQuotaBonus,
        Random rng)
    {
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        var uniques = LeagueFor(player).HardMode ? HardModeUniques : Uniques;
        var results = new List<Item>();

        var port = portRow >= 1 && portRow < OperationsData.Ports.Length ? OperationsData.Ports[portRow] : OperationsData.Ports[1];
        bool isKarui = port.IsKarui;

        ulong oreVal = 0, cropVal = 0;
        for (int i = 0; i < 10 && i < cargo.Length; i++)
            oreVal += (ulong)cargo[i] * (ulong)OperationsData.Exports[i].ShippingValue;
        for (int i = 10; i < 15 && i < cargo.Length; i++)
            cropVal += (ulong)cargo[i] * (ulong)OperationsData.Exports[i].ShippingValue;

        double totalResourceVal = Math.Max(1.0, oreVal + cropVal);
        double cropShare = cropVal / totalResourceVal;
        double oreShare = oreVal / totalResourceVal;

        double valueScale = Math.Log10(Math.Max(10_000.0, effectiveValue)) - 3.5;
        int totalRolls = Math.Clamp((int)Math.Round(valueScale * 9.5 * (hadQuotaBonus ? 1.15 : 1.0)), 3, 48);

        int tattooSet = port.Id switch
        {
            "NgakanuIsland" => 0,
            "TeOnui" => 1,
            "MotiAro" => 2,
            _ => -1,
        };
        var tattoos = TattooCatalogue.ShipmentPool(tattooSet);
        var runegrafts = OperationsData.ActiveRunegrafts;
        if ((isKarui ? tattoos.Count : runegrafts.Length) > 0)
        {
            double specialtyBudget = (effectiveValue / 250_000.0) * (isKarui ? 0.85 : 1.35);
            int specialtyCount = Math.Clamp((int)Math.Floor(specialtyBudget)
                + (rng.NextDouble() < (specialtyBudget % 1.0) ? 1 : 0), effectiveValue >= 100_000 ? 1 : 0, 8);
            for (int i = 0; i < specialtyCount; i++)
            {
                var type = isKarui ? catalog.Find(tattoos[rng.Next(tattoos.Count)].Id)
                    : catalog.ByHash(runegrafts[rng.Next(runegrafts.Length)].Hash);
                if (type is { Supported: true }) results.Add(ItemCatalog.Create(type));
            }
        }

        int currencyRolls = oreVal == 0 ? 0 : Math.Clamp((int)Math.Round(totalRolls * oreShare), 1, 32);
        var currencyCounts = new Dictionary<uint, (ItemCatalog.BaseType Type, int Count)>();
        for (int i = 0; i < currencyRolls; i++)
        {
            double tierRoll = rng.NextDouble();
            string[] pool = effectiveValue >= 2_000_000 && tierRoll < 0.14 ? HighCurrencyNames
                : effectiveValue >= 300_000 && tierRoll < 0.42 ? MidCurrencyNames
                : CommonCurrencyNames;

            string name = pool[rng.Next(pool.Length)];
            if (name == "Mirror Shard" && effectiveValue < 15_000_000) name = "Divine Orb";
            if (catalog.Find(name) is not { Supported: true } bt) continue;
            int qty = pool == HighCurrencyNames ? 1
                : pool == MidCurrencyNames ? rng.Next(1, 4)
                : rng.Next(2, 9);
            if (currencyCounts.TryGetValue(bt.Hash, out var cur))
                currencyCounts[bt.Hash] = (bt, cur.Count + qty);
            else
                currencyCounts[bt.Hash] = (bt, qty);
        }
        foreach (var (_, (bt, totalQty)) in currencyCounts)
        {
            int left = totalQty;
            int maxStack = Math.Max(1, (int)bt.MaxStack);
            while (left > 0)
            {
                int stack = Math.Min(left, maxStack);
                results.Add(ItemCatalog.Create(bt) with { StackSize = (ushort)stack });
                left -= stack;
            }
        }

        int equipRolls = cropVal == 0 ? 0 : Math.Clamp((int)Math.Round(totalRolls * cropShare), 1, 16);
        int itemLevel = Math.Clamp(Math.Max(75, (int)player.Pools.Level + 2), 68, 86);
        var equipBases = catalog.All.Where(t =>
            ItemDrops.Droppable(t) && !t.Stackable && t.DropLevel <= itemLevel
            && OperationsData.IsRecombinableClass(t.Class)).ToList();

        var drops = DropsFor(player);
        var equipmentIds = equipBases.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var eligibleUniques = equipRolls == 0 ? [] : uniques.All
            .Where(u => equipmentIds.Contains(u.BaseTypeId) && drops.IsDropEligibleUnique(u, itemLevel))
            .ToList();
        double uniqueChance = Math.Clamp(0.05 + Math.Max(0, dustMult - 1.0) * 0.12 + (isKarui ? 0.04 : 0.0), 0.05, 0.35);
        for (int i = 0; i < equipRolls && equipBases.Count > 0; i++)
        {
            if (rng.NextDouble() < uniqueChance && eligibleUniques.Count > 0)
            {
                var def = eligibleUniques[rng.Next(eligibleUniques.Count)];
                if (uniques.Create(def, rng) is { } uniqueItem && catalog.ByHash(uniqueItem.TypeHash) is { Supported: true })
                {
                    results.Add(uniqueItem with { ItemLevel = (byte)itemLevel, Identified = true });
                    continue;
                }
            }

            var baseType = equipBases[rng.Next(equipBases.Count)];
            var rolled = rolls.Roll(ItemCatalog.Create(baseType) with { ItemLevel = (byte)itemLevel }, ItemRarity.Rare, rng);
            results.Add(rolled with { Identified = true });
        }

        return results;
    }

    int FindCommandeeredShip(string account, string league)
    {
        var snap = host.ReadSnapshot(account, league);
        if (snap is null) return -1;
        foreach (var s in snap.Ships)
            if (s.BossPending && s.State == ShipStateCommandeered) return s.ShipIndex;
        return -1;
    }

    static VillageStore.TownSnapshot EnsurePortQuotas(VillageStore.TownSnapshot snap)
    {
        var existingPorts = snap.PortQuotas.Select(q => q.PortId).ToHashSet();
        bool missing = false;
        for (int p = 1; p <= OperationsData.PortCount; p++)
            if (!existingPorts.Contains(p)) { missing = true; break; }
        if (!missing) return snap;

        var list = snap.PortQuotas.ToList();
        for (int p = 1; p <= OperationsData.PortCount; p++)
        {
            if (existingPorts.Contains(p)) continue;
            int seed = unchecked((int)(snap.Town.ShippingSeed ^ (p * 4219)));
            list.AddRange(GeneratePortQuotas(p, new Random(seed)));
        }
        list.Sort((a, b) => a.PortId != b.PortId ? a.PortId.CompareTo(b.PortId) : a.QuotaIndex.CompareTo(b.QuotaIndex));
        return snap with { PortQuotas = list };
    }

    static List<VillageStore.PortQuotaRow> GeneratePortQuotas(int portRow, Random rng)
    {
        var pool = Enumerable.Range(0, 15).ToList();
        var port = portRow >= 1 && portRow < OperationsData.Ports.Length ? OperationsData.Ports[portRow] : OperationsData.Ports[1];
        double distScale = 1.0 + port.DistanceFromPort / 1200.0;
        double tierScale = Math.Max(1.0, OperationsData.QuotaTier / 4.0);

        var quotas = new List<VillageStore.PortQuotaRow>(OperationsData.QuotasPerPort);
        for (int i = 0; i < OperationsData.QuotasPerPort; i++)
        {
            int pickIdx = rng.Next(pool.Count);
            int expRow = pool[pickIdx];
            pool.RemoveAt(pickIdx);
            int unitVal = Math.Max(4, OperationsData.Exports[expRow].ShippingValue);
            long targetVal = (long)(20_000 * distScale * tierScale * (0.75 + rng.NextDouble() * 0.75));
            long req = Math.Clamp((targetVal / unitVal / 50) * 50, 50, 250_000);
            int bonusPct = 20 + i * 10 + (port.RiskMultiplier > 1.0 ? 15 : 0);
            quotas.Add(new VillageStore.PortQuotaRow(portRow, i, expRow, req, 0, bonusPct));
        }
        return quotas;
    }

    static InstanceVillage.PortQuotaSlot[] BuildQuotaWireSlots(List<VillageStore.PortQuotaRow>? rows)
    {
        var slots = new InstanceVillage.PortQuotaSlot[OperationsData.QuotasPerPort];
        if (rows is null) return slots;
        foreach (var r in rows)
        {
            if (r.QuotaIndex < 0 || r.QuotaIndex >= slots.Length) continue;
            slots[r.QuotaIndex] = new InstanceVillage.PortQuotaSlot(
                (byte)Math.Clamp(r.ResourceId, 0, 15),
                (uint)Math.Clamp(r.RequiredAmount, 0, 0x0fffffffL),
                (uint)Math.Clamp(r.FulfilledAmount, 0, 0x0fffffffL));
        }
        return slots;
    }
}

using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    sealed record DeferredDrop(uint MonsterId, Item[] Items);
    sealed record PendingWithdrawal(string Id, string Owner, Item[] Items);
    // One ContentState key per record: ConcurrentDictionary key writes/removes are atomic across a module reload.
    const string DeferredDropKeyPrefix = "Ultimatum/DeferredDrop/";
    const string PendingWithdrawalKeyPrefix = "Ultimatum/PendingWithdrawal/";
    static string DeferredDropKey(string id) => DeferredDropKeyPrefix + id;
    static string PendingWithdrawalKey(string id) => PendingWithdrawalKeyPrefix + id;

    static void AddCapturedDrop(Live live, uint id)
    {
        if (!live.DropCaptured.Add(id)) return;
        live.DropCapturedOrder.Enqueue(id);
        while (live.DropCaptured.Count > UltimatumRun.Snapshot.MaxCapturedDrops && live.DropCapturedOrder.Count > 0)
        {
            uint old = live.DropCapturedOrder.Dequeue();
            if (live.FinalLootPending && old == live.FinalLootMonster)
            {
                live.DropCapturedOrder.Enqueue(old);
                continue;
            }
            live.DropCaptured.Remove(old);
        }
    }

    static void RemoveCapturedDrop(Live live, uint id)
    {
        if (!live.DropCaptured.Remove(id)) return;
        if (live.DropCapturedOrder.Count == 0) return;
        var kept = live.DropCapturedOrder.Where(existing => existing != id && live.DropCaptured.Contains(existing)).ToArray();
        live.DropCapturedOrder.Clear();
        foreach (uint existing in kept) live.DropCapturedOrder.Enqueue(existing);
    }

    static void QueueDeferredDrop(InstanceState instance, uint monsterId, IEnumerable<Item> items)
    {
        var record = new DeferredDrop(monsterId, [.. items]);
        string key = DeferredDropKey(Guid.NewGuid().ToString("N"));
        instance.ContentState[key] = JsonSerializer.Serialize(record);
    }

    static bool ApplyDeferredDrop(Live live, uint dropId, Item[] items, Player p, out bool releaseLate)
    {
        releaseLate = false;
        bool changed = false;
        lock (live.Checkpoint)
        {
            if (live.Retired) return false;
            lock (live.HeldLoot)
            {
                if (live.FinalLootSettled.Contains(dropId)) return false;
                if (live.FinalLootPending && live.FinalLootMonster == dropId)
                {
                    AddCapturedDrop(live, dropId);
                    if (items.Length > 0) live.HeldLoot.AddRange(items);
                    live.FinalLootSettled.Add(dropId);
                    ClearFinalLoot(live);
                    changed = true;
                }
                else if (live.LateFinalLoot.Remove(dropId))
                {
                    AddCapturedDrop(live, dropId);
                    live.FinalLootSettled.Add(dropId);
                    if (items.Length > 0)
                    {
                        live.PendingPayout.AddRange(items);
                        releaseLate = true;
                    }
                    changed = true;
                }
                else if (live.Run.Current == UltimatumRun.Stage.Fighting)
                {
                    AddCapturedDrop(live, dropId);
                    if (items.Length > 0) live.HeldLoot.AddRange(items);
                    changed = true;
                }
                else if (live.Run.Current == UltimatumRun.Stage.Failed)
                {
                    live.FinalLootSettled.Add(dropId);
                    changed = true;
                }
            }
            if (changed) Keep(p, live, defer: true);
        }
        return changed;
    }

    static bool ApplyQueuedDeferredDrops(Player p, Live live)
    {
        if ((live.Home ?? p.Instance) is not { } instance) return false;
        bool release = false;
        foreach (var (key, _) in instance.ContentState)
        {
            if (!key.StartsWith(DeferredDropKeyPrefix, StringComparison.Ordinal)) continue;
            if (live.Retired) break;
            if (!instance.ContentState.TryRemove(key, out string? text)) continue;
            DeferredDrop? record;
            try { record = JsonSerializer.Deserialize<DeferredDrop>(text); }
            catch (JsonException) { record = null; }
            if (record is null) continue;
            if (live.Retired) { QueueDeferredDrop(instance, record.MonsterId, record.Items ?? []); break; }
            bool applied = ApplyDeferredDrop(live, record.MonsterId, record.Items ?? [], p, out bool late);
            if (applied)
            {
                if (late) release = true;
            }
            else if (live.Retired)
            {
                QueueDeferredDrop(instance, record.MonsterId, record.Items ?? []);
                break;
            }
        }
        return release;
    }

    static string AddPendingWithdrawal(InstanceState instance, string owner, IEnumerable<Item> items)
    {
        string id = Guid.NewGuid().ToString("N");
        instance.ContentState[PendingWithdrawalKey(id)] = JsonSerializer.Serialize(new PendingWithdrawal(id, owner, [.. items]));
        return id;
    }

    static IReadOnlyList<(string Key, PendingWithdrawal Record)> ReadPendingWithdrawals(InstanceState instance)
    {
        List<(string, PendingWithdrawal)>? result = null;
        foreach (var (key, text) in instance.ContentState)
        {
            if (!key.StartsWith(PendingWithdrawalKeyPrefix, StringComparison.Ordinal)) continue;
            PendingWithdrawal? record;
            try { record = JsonSerializer.Deserialize<PendingWithdrawal>(text); }
            catch (JsonException) { record = null; }
            if (record is not null) (result ??= []).Add((key, record));
        }
        return result is null ? Array.Empty<(string, PendingWithdrawal)>() : result;
    }

    static bool RemovePendingWithdrawal(InstanceState instance, string id) =>
        instance.ContentState.TryRemove(PendingWithdrawalKey(id), out _);

    static void RestorePendingWithdrawalParties(InstanceState instance, Live live)
    {
        foreach (var (_, record) in ReadPendingWithdrawals(instance))
        {
            if (live.Party.Find(record.Owner) is not { Status: UltimatumParty.Status.Active }) continue;
            live.Party.Withdraw(record.Owner);
            if (!live.Party.Any) live.Run.Claim();
            live.Dirty = true;
        }
    }

    static void RequeuePendingWithdrawal(InstanceState instance, PendingWithdrawal record, int fromIndex)
    {
        if (fromIndex < record.Items.Length)
            AddPendingWithdrawal(instance, record.Owner, record.Items[fromIndex..]);
    }

    async Task ReconcilePendingWithdrawals(Player p, Live live)
    {
        if ((live.Home ?? p.Instance) is not { } instance) return;
        foreach (var (key, record) in ReadPendingWithdrawals(instance))
        {
            if (live.Retired) return;
            // Leave an absent owner's personal reward record queued until they return instead of assigning their
            // shared:false ground items to the unrelated tick driver.
            var target = string.Equals(record.Owner, CharacterName(p), StringComparison.Ordinal) ? p
                : instance.PlayersSnapshot.FirstOrDefault(peer => string.Equals(CharacterName(peer), record.Owner, StringComparison.Ordinal)
                    && !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance));
            if (target is null) continue;
            // Claim one record at a time. If retirement interrupts it, the unplaced suffix is re-persisted under a fresh
            // key so the replacement module places the rest exactly once.
            if (!instance.ContentState.TryRemove(key, out _)) continue;
            if (live.Retired)
            {
                RequeuePendingWithdrawal(instance, record, 0);
                return;
            }
            int placed = 0;
            try
            {
                for (; placed < record.Items.Length; placed++)
                {
                    if (live.Retired)
                    {
                        RequeuePendingWithdrawal(instance, record, placed);
                        return;
                    }
                    var item = record.Items[placed];
                    var ground = new WorldItemObject(live.X, live.Y, item);
                    uint id = instance.Ground.Add(ground, target, shared: false);
                    if (id == 0 || target.Closed || target.LeavingArea || !ReferenceEquals(target.Instance, instance)
                        || !GameEvents.AllowsLoot(target)) continue;
                    try { await SendGroundItem(target, id, ground, "Ultimatum earned reward", justDropped: true); }
                    catch (Exception e) { Console.WriteLine($"[ultimatum] reconciled reward notification failed: {e.Message}"); }
                }
            }
            catch
            {
                RequeuePendingWithdrawal(instance, record, placed);
                throw;
            }
        }
    }

    // What a round gives in 3.29 (poewiki, Ultimatum, Rewards), by the names of the client's
    // map_ultimatum_reward_*_chance_+% stats: "heist" is Rogue's Markers and "fragments" Offering to the Goddess.
    // The client's other stats (gem, essence, legion, blight, ...) stay from earlier versions. The weights are ours.
    static readonly (string Category, int Weight)[] RewardCategories =
    [
        ("currency_items", 100), ("divination_cards", 60), ("corrupted_rares", 50), ("unique_items", 40), ("maps", 40),
        ("catalyst", 30), ("jewellery", 20), ("inscribed_ultimatums", 20), ("heist", 15), ("fragments", 10),
    ];

    // Rewards stop growing after round 10 in 3.29. A bonus to the reward tiers brings all of these rounds forward.
    const int LastRewardWave = 10, TwiceCorruptedWave = 5, ValuableWave = 8;
    const int TwiceCorruptedPercent = 25, ValuablePercent = 15; // ours

    void TrialDrops(DropRoll drop)
    {
        var p = drop.Player;
        var live = Of(p);
        uint dropId = drop.Monster.ObjectId;
        bool member = live?.Members.ContainsKey(dropId) == true;
        bool register = false;
        if (live is not null && member)
        {
            lock (live.Checkpoint)
                lock (live.HeldLoot)
                    register = live.Run.Current == UltimatumRun.Stage.Fighting
                        || live.FinalLootPending && live.FinalLootMonster == dropId
                        || live.LateFinalLoot.Contains(dropId)
                        || live.DropCaptured.Contains(dropId)
                        || live.FinalLootSettled.Contains(dropId);
        }
        // Trial monsters drop nothing at their corpse while the round runs: their loot is held and falls around the
        // altar once that round is completed successfully (a failed round forfeits it). The last kill's drop arrives
        // after MonsterKilled in Combat and after the queued kill notification for projectiles: hold it too and
        // checkpoint it before the deferred finish releases the batch. Late rolls of an already settled final kill
        // are paid once at the altar instead of falling on the corpse or entering a later wave.
        if (live is not null && member && register)
        {
            drop.AddPlacing(drops =>
            {
                bool Handoff()
                {
                    // The registered callback outlived its module/live state: persist its items under a unique key for
                    // this instance's next module to apply, and never leave them as a corpse duplicate.
                    var pendingItems = drops.Count > 0 ? drops.Select(d => d.Item).ToArray() : [];
                    if ((live.Home ?? p.Instance) is { } ownerInstance)
                        QueueDeferredDrop(ownerInstance, dropId, pendingItems);
                    drops.Clear();
                    return true;
                }
                if (stopped || live.Retired) { Handoff(); return; }
                bool accepted = false, finalHit = false, lateHit = false, forfeited = false, scheduleLate = false, retiredHere = false;
                int added = 0;
                lock (live.Checkpoint)
                {
                    if (stopped || live.Retired)
                    {
                        retiredHere = true;
                    }
                    else
                    {
                    lock (live.HeldLoot)
                    {
                        if (live.FinalLootSettled.Contains(dropId))
                        {
                            // The final roll was already delivered/cancelled: discard a duplicate placement.
                            drops.Clear();
                            return;
                        }
                        if (live.LateFinalLoot.Remove(dropId))
                        {
                            lateHit = true;
                            live.FinalLootSettled.Add(dropId);
                            if (live.DropCaptured.Contains(dropId) || live.Run.Current == UltimatumRun.Stage.Failed)
                                forfeited = true;
                            else
                            {
                                AddCapturedDrop(live, dropId);
                                if (drops.Count > 0)
                                {
                                    live.PendingPayout.AddRange(drops.Select(d => d.Item));
                                    added = drops.Count;
                                }
                                accepted = true;
                            }
                        }
                        else
                        {
                            finalHit = live.FinalLootPending && live.FinalLootMonster == dropId;
                            accepted = live.Run.Current == UltimatumRun.Stage.Fighting || finalHit;
                            if (accepted)
                            {
                                AddCapturedDrop(live, dropId);
                                if (drops.Count > 0)
                                {
                                    live.HeldLoot.AddRange(drops.Select(d => d.Item));
                                    added = drops.Count;
                                }
                                if (finalHit)
                                {
                                    live.FinalLootSettled.Add(dropId);
                                    ClearFinalLoot(live);
                                }
                            }
                        }
                    }
                    if (forfeited)
                    {
                        // The round failed or the drop already paid; consume the duplicate/stale placement.
                        drops.Clear();
                        Keep(p, live, defer: true);
                        return;
                    }
                    if (!accepted || added == 0 && !finalHit && !lateHit) return;
                    if (Keep(p, live, defer: true))
                    {
                        if (added > 0) drops.Clear();
                        scheduleLate = lateHit && added > 0;
                    }
                    else
                    {
                        // Snapshot rejected (retired): undo the held copy and route the drops to the durable handoff.
                        lock (live.HeldLoot)
                        {
                            if (lateHit) live.PendingPayout.RemoveRange(live.PendingPayout.Count - added, added);
                            else if (added > 0) live.HeldLoot.RemoveRange(live.HeldLoot.Count - added, added);
                            RemoveCapturedDrop(live, dropId);
                            if (lateHit || finalHit) live.FinalLootSettled.Remove(dropId);
                            if (lateHit) live.LateFinalLoot.Add(dropId);
                        }
                        if (finalHit)
                        {
                            live.FinalLootMonster = dropId;
                            live.FinalLootPending = true;
                            live.FinalLootAwaitingKill = false;
                            SetFinalLootKiller(live, p);
                            SetFinalLootProducer(live, p);
                            live.FinalLootDeadline = AreaTime(p) + FinalLootGraceSeconds;
                        }
                        retiredHere = true;
                    }
                    }
                }
                if (retiredHere) { Handoff(); return; }
                if (scheduleLate) _ = ReleaseLateFinalLootAsync(p, live);
            });
        }
        if (drop.Monster.VarietyId != UltimatumTables.Boss) return;
        if (!member && p.Layout.Id != StandaloneTrialmasterArea) return;

        // The Tower uses the same variety, without any of the trial's map bonuses.
        int duplicate = member ? S(p, "map_ultimatum_reward_duplicated_chance_%") : 0;
        drop.AddTransform(items => FinishBossUnique(p, items, duplicate, Random.Shared));
        if (!member || live is null) return;
        if (MapRunOf(p) is { } run && (run.Atlas || p.Layout.Id == BossArena)
            && run.Mods.ContentFlags.Contains(MapInfluence.OriginatorVoidstoneRewards)
            && TrialmasterSupport(ItemsFor(p), LeagueFor(p).Rules, live.Level, Random.Shared) is { } gem)
            drop.Made.Add(gem);
        if (Stats(p).GetValueOrDefault(Stat.MapTrialmasterDropsStackOfCatalysts) > 0
            && PickBase(p, live.Level, "catalyst", Random.Shared) is { } catalyst)
            drop.Stacks.Add((catalyst.Id, 10));
    }

    async Task ReleaseHeldLoot(Player p, Live live)
    {
        var instance = live.Home ?? p.Instance;
        if (instance is null) return; // keep it persisted for the next entry into the original instance
        var viewers = instance.PlayersSnapshot
            .Where(peer => ReferenceEquals(peer.Instance, instance) && peer.HasClient && peer.Connection.PlayerSent
                && !peer.Closed && !peer.LeavingArea && GameEvents.AllowsLoot(peer))
            .ToArray();
        // Resolve a valid in-instance anchor before claiming the durable batch: when nobody eligible is in the original
        // instance, keep PendingPayout persisted for a later entry instead of placing with a player whose layout or
        // instance no longer owns the altar.
        var anchor = viewers.FirstOrDefault()
            ?? (ReferenceEquals(p.Instance, instance) && !p.Closed && !p.LeavingArea && GameEvents.AllowsLoot(p) ? p : null);
        if (anchor is null) return;
        List<Item> pending;
        // Claim the batch and persist its removal before the first ground add. Retirement before the claim leaves the
        // batch to the replacement module; retirement after the claim cannot replay it (the old live still finishes
        // placing all stacks in memory).
        lock (live.Checkpoint)
        {
            if (live.Retired) return;
            lock (live.HeldLoot)
            {
                if (live.PendingPayout.Count == 0) return;
                pending = [.. live.PendingPayout];
                live.PendingPayout.Clear();
            }
            live.CheckpointVersion++;
            live.Dirty = true;
            if (!Flush(instance, live))
            {
                lock (live.HeldLoot)
                {
                    live.PendingPayout.InsertRange(0, pending);
                }
                return;
            }
        }
        bool dropsEnabled = Environment.GetEnvironmentVariable("Game_DROPS") != "0";
        var placed = new List<(uint Id, WorldItemObject Ground)>();
        if (dropsEnabled)
        {
            var catalog = ItemsFor(anchor);
            var drops = new List<ItemDrops.Drop>();
            var extras = new List<Item>();
            foreach (var item in pending)
                if (catalog.ByHash(item.TypeHash) is { } type) drops.Add(new ItemDrops.Drop(item, type));
                else extras.Add(item);
            var stacked = ItemDrops.Stacked(drops).Select(d => d.Item).Concat(extras).ToList();
            int i = 0;
            foreach (var item in stacked)
            {
                double angle = i * 2.399963229728653, radius = 4 + Math.Sqrt(i) * 1.5;
                (int X, int Y) near = ((int)Math.Round(live.X + Math.Cos(angle) * radius),
                    (int)Math.Round(live.Y + Math.Sin(angle) * radius));
                var at = anchor.Layout.Validated(near);
                var ground = new WorldItemObject(at.X, at.Y, item);
                uint id = instance.Ground.Add(ground, anchor);
                if (id != 0) placed.Add((id, ground));
                i++;
            }
        }
        // The pending batch was cleared durably before the first ground add; a failed send or a reload cannot duplicate
        // ground items, and disconnecting one viewer cannot lose or block the others.
        if (!dropsEnabled || placed.Count == 0) return;
        if (viewers.Length == 0 && !anchor.Closed && !anchor.LeavingArea && ReferenceEquals(anchor.Instance, instance))
            viewers = [anchor];
        foreach (var viewer in viewers)
        {
            foreach (var (id, ground) in placed)
            {
                try { await SendGroundItem(viewer, id, ground, "Ultimatum monster loot", justDropped: true); }
                catch (Exception e)
                {
                    Console.WriteLine($"[ultimatum] held-loot notification to {viewer.Connection.Remote} failed: {e.Message}");
                    break;
                }
            }
        }
        if (GameServer.Core.Diagnostics.ServerTrace.Drops)
            Console.WriteLine($"[ultimatum] placed {placed.Count} ground stack(s) from {pending.Count} held item(s) at ({live.X}, {live.Y})");
    }

    async Task ReleaseLateFinalLootAsync(Player p, Live live)
    {
        try { await ReleaseHeldLoot(p, live); }
        catch (Exception e)
        {
            Console.WriteLine($"[ultimatum] late final loot release failed: {e.Message}");
        }
    }

    // Prove Yourself Worthy also applies to the Trialmaster's primary unique. Copy the finished item,
    // including Ixchel's catalyst roll, once per kill. Independent drops and banked previews roll separately.
    static void FinishBossUnique(Player p, List<ItemDrops.Drop> items, int duplicate, Random rng)
    {
        if (!DropDataProvider.Default.Current.BossPoolsOrEmpty.TryGetValue(UltimatumTables.Boss, out var pool)) return;
        for (int i = 0; i < items.Count; i++)
        {
            var drop = items[i];
            if (drop.Item.Rarity != ItemRarity.Unique || UniquesFor(p).NameOf(drop.Item) is not { } name
                || !pool.Any(r => r.Enabled && r.PoolGroup == "guaranteed_unique" && r.ItemId == name)) continue;
            // Use the trial's catalyst pool. AlternateQualityTypes also contains two Mirage-only types.
            if (name == "Ixchel's Temptation" && drop.Item.Quality == 0
                && PickBase(p, drop.Item.ItemLevel, "catalyst", rng) is { } catalyst
                && ItemsFor(p).AlternateQualityOf(catalyst) is byte quality
                && CurrencyEffects.RandomJewelleryQuality(drop.Item, drop.Type, [quality], rng, ItemsFor(p).Mods) is { } ring)
                items[i] = drop with { Item = ring };
            if (duplicate > 0 && rng.Next(100) < duplicate) items.Add(items[i]);
            return;
        }
    }

    // The two exceptional supports require the Originator Voidstone. Estimate the combined chance
    // as for the Atlas voidstone reward (50 per 10,000). The server split isn't published.
    static Item? TrialmasterSupport(ItemCatalog items, LeagueRules rules, byte level, Random rng)
    {
        if (rng.Next(10000) >= 50) return null;
        var choices = TrialmasterSupports.Where(rules.AllowsGemBase).Select(items.ById).OfType<ItemCatalog.BaseType>()
            .Where(t => t.Supported && t.DropLevel <= level && items.Gem(t) is { Variants: [{ Creatable: true, Effect: var effect }, ..] }
                && ClientTables.TableOrEmpty("GrantedEffects").Row(effect)?.TextOrNull("Id") is { } id && rules.AllowsGemEffect(id))
            .ToArray();
        return choices.Length == 0 ? null : ItemCatalog.Create(choices[rng.Next(choices.Length)], random: rng);
    }

    static readonly string[] TrialmasterSupports =
        ["Metadata/Items/Gems/SupportGemVaalTemptation", "Metadata/Items/Gems/SupportGemMachinations"];

    static ItemCatalog.BaseType? PickBase(Player p, byte level, string category, Random rng)
    {
        var pool = RewardPool(p, level, category);
        if (pool.Length == 0) return null;
        if (category != "catalyst") return pool[rng.Next(pool.Length)];
        // The same enabled bases and relative weights as the drop catalog.
        var drops = DropsFor(p);
        double pick = rng.NextDouble() * pool.Sum(t => drops.PublishedCategoryWeight(category, t.Id));
        foreach (var t in pool)
            if ((pick -= drops.PublishedCategoryWeight(category, t.Id)) < 0) return t;
        return null;
    }

    static ItemCatalog.BaseType[] RewardPool(Player p, byte level, string category)
    {
        var items = ItemsFor(p);
        ItemCatalog.BaseType[] One(string id) => items.Find(id) is { } type ? [type] : [];
        IEnumerable<ItemCatalog.BaseType> candidates = category switch
        {
            "maps" when level >= 68 => One($"Metadata/Items/Maps/MapKeyTier{Math.Clamp(level - 67, 1, 16)}")
                .Where(t => t.Class == "MapKey"),
            "catalyst" => ClientTables.TableOrEmpty("AlternateQualityTypes").Where(row => row.Bool("IsCatalyst"))
                .Select(row => items.Row(row.Int("Item"))).OfType<ItemCatalog.BaseType>(),
            "heist" => One("Metadata/Items/Heist/HeistCoin"),
            "fragments" => One("Metadata/Items/MapFragments/CurrencyOfferingToTheGoddess"),
            "jewellery" => items.All.Where(t => t.Class is "Ring" or "Amulet" or "Belt" && ItemDrops.Droppable(t)),
            "corrupted_rares" => items.All.Where(t =>
                ItemDrops.EquipmentClasses.Contains(t.Class) && ItemDrops.Droppable(t)),
            _ => [],
        };
        return [.. candidates.Where(t => t.Supported && t.DropLevel <= level)];
    }

    static Item? RollReward(Player p, byte level, int round, Random rng, bool mapOwner)
    {
        int wave = Math.Clamp(round + S(p, "map_ultimatum_reward_tiers_+"), 1, LastRewardWave);
        // Waves 4 and 8 always offer catalysts. Both Catalysing and Inscription explicitly address the map owner.
        if ((wave is 4 or 8 || mapOwner && Stats(p).GetValueOrDefault(Stat.MapUltimatumRewardsAreCatalysts) > 0)
            && RollCategory(p, level, wave, rng, mapOwner, "catalyst") is { } catalyst) return catalyst;
        // Category weights and stack growth are server calibration; native area stats multiply the corresponding category.
        var pools = RewardCategories.Where(c => wave >= ValuableWave || c.Category != "inscribed_ultimatums")
            .Select(c => (c.Category, Weight: Math.Max(0L,
                c.Weight * (100L + S(p, $"map_ultimatum_reward_{c.Category}_chance_+%")))))
            .Where(c => c.Weight > 0).ToList();
        // Draw lazily. A level-gated or disabled pool cannot consume a reward slot.
        while (pools.Count > 0)
        {
            long pick = rng.NextInt64(pools.Sum(c => c.Weight));
            int index = pools.FindIndex(c => (pick -= c.Weight) < 0);
            string category = pools[index].Category;
            if (RollCategory(p, level, wave, rng, mapOwner, category) is { } item) return item;
            pools.RemoveAt(index);
        }
        return null;
    }

    static bool ValuableCurrency(ItemCatalog.BaseType type) =>
        type.Id is "Metadata/Items/Currency/CurrencyModValues" or "Metadata/Items/Currency/CurrencyAddModToRare"
            or "Metadata/Items/Currency/CurrencyRemoveMod" or "Metadata/Items/Currency/CurrencyRerollDefences"
            or "Metadata/Items/Currency/CurrencyFractureRare" or "Metadata/Items/Currency/CurrencyHinekorasLock"
            or "Metadata/Items/Currency/CurrencyDuplicate";

    static double CurrencyWeight(ItemCatalog.BaseType type) =>
        DropDataProvider.Default.Current.CurrencyWeights.TryGetValue(type.Id, out var row) ? row.Weight : 10.0;

    static int MapQuantity(Player p) => Stats(p).GetValueOrDefault(Stat.MapItemDropQuantityPlusPct)
        + Stats(p).GetValueOrDefault(Stat.MapImplicitItemDropQuantityPlusPct)
        + Stats(p).GetValueOrDefault(Stat.MapUnscaledItemDropQuantityPlusPct);

    static int CorruptedImplicits(int wave, Random rng) =>
        wave >= TwiceCorruptedWave && rng.Next(100) < TwiceCorruptedPercent ? 2 : 1;

    /// <summary>The item corrupted, with one or two Vaal implicits in place of its own; null without any.</summary>
    static Item? WithVaalImplicits(Player p, ItemCatalog.BaseType type, Item item, int count, Random rng)
    {
        var mods = ItemsFor(p).Mods;
        bool Vaal(ItemMod mod) => mod.Section == ModSection.Implicit && mods.ByHash(mod.Hash)?.GenerationType == 5;
        var corrupted = VaalCorruption.TwoCorruptedImplicits(ItemsFor(p), RollsFor(p), type, item, rng);
        int made = corrupted.Mods.Count(Vaal);
        if (made < count) return null;
        if (made == count) return corrupted;
        // Two different implicits come at once. Without the second one the first is an ordinary single roll.
        int second = corrupted.Mods.ToList().FindLastIndex(Vaal);
        return corrupted with { Mods = [.. corrupted.Mods.Where((_, i) => i != second)] };
    }

    static Item? RollUniqueReward(Player p, byte level, int wave, Random rng)
    {
        var drops = DropsFor(p);
        var catalog = ItemsFor(p);
        int implicits = CorruptedImplicits(wave, rng);
        // The least rare unique tier allowed: single corruptions lose tier 5 from wave 5 and tier 4 from wave 9.
        int least = implicits == 2 || wave < 5 ? 5 : wave < 9 ? 4 : 3;
        bool RareEnough(string name) =>
            drops.UniqueTierOf(name) is not ['T', >= '0' and <= '9' and var tier] || tier - '0' <= least;
        // Three encounter-only uniques join the ordinary round pool, retaining level and league weights.
        var uniques = UniquesFor(p).All.Where(u =>
            (!u.EncounterOnly || u.Name is "Temptation Step" or "Gamblesprint" or "Relic of the Pact")
            && drops.IsDropEligibleUnique(u.EncounterOnly ? u with { EncounterOnly = false } : u, level)
            && catalog.Find(u.BaseTypeId) is
                { Supported: true, CanBeCorrupted: true, CanBeMirrored: true, Unmodifiable: false } type
            && ItemDrops.EquipmentClasses.Contains(type.Class) && RareEnough(u.Name)).ToArray();
        // A unique whose base has too few corrupted implicits is drawn again.
        for (int i = 0; i < 12; i++)
            if (drops.PickUnique(uniques, rng) is { } selected
                && UniquesFor(p).Create(selected with { ItemLevel = level }, rng) is { } unique
                && catalog.ByHash(unique.TypeHash) is { } type
                && UniqueCatalog.WithUniqueSockets(unique, type, catalog, rng, naturalDropSockets: true) is var whole
                && WithVaalImplicits(p, type, whole, implicits, rng) is { } item) return item;
        return null;
    }

    static Item? RollCategory(Player p, byte level, int wave, Random rng, bool mapOwner, string category)
    {
        if (category == "inscribed_ultimatums") return CreateInscribedReward(p, level, rng);
        if (category == "unique_items") return RollUniqueReward(p, level, wave, rng);
        if (category == "heist"
            && Stats(p).GetValueOrDefault(Stat.MapDisableHeistCoinContractBlueprintDrops) > 0) return null;
        int tier = wave + (wave * AstrolabeTier(p) + 2) / 4;
        // From wave 8 some of the currency is valuable. The commonest orbs end with wave 4 (ours).
        bool valuable = wave >= ValuableWave && rng.Next(100) < ValuablePercent;
        var weighted = category == "currency_items"
            ? DropsFor(p).CurrencyDrop(level, rng, excludeScrolls: true,
                accepts: t => ValuableCurrency(t) == valuable && (wave < 5 || CurrencyWeight(t) < 100))
            : category == "divination_cards" ? DropsFor(p).Card(rng, level, areaId: null, mapTier: 0) : null;
        var type = category is "currency_items" or "divination_cards" ? weighted?.Type : PickBase(p, level, category, rng);
        if (type is null) return null;
        int stackCount = category switch
        {
            "currency_items" => CurrencyWeight(type) switch
            {
                >= 80 => Math.Min(tier, 8), >= 20 => Math.Clamp((tier + 1) / 2, 1, 4),
                >= 4 => Math.Clamp((tier + 2) / 4, 1, 3), _ => 1,
            },
            "divination_cards" => DropsFor(p).PublishedCategoryWeight("card", type.Id) >= 0.002
                ? Math.Clamp((tier + 1) / 3, 1, 3) : 1,
            // Catalysts are the only reward the map's item quantity scales.
            "catalyst" => tier * (100 + Math.Max(0, MapQuantity(p))) / 100,
            "heist" => 20 * tier,
            "fragments" => 1,
            _ => tier,
        };
        var item = (weighted?.Item ?? ItemCatalog.Create(type)) with { ItemLevel = level,
            StackSize = (ushort)Math.Clamp(stackCount, 1, Math.Max(1, (int)type.MaxStack)) };
        if (category == "corrupted_rares")
        {
            var (sockets, links) = ItemsFor(p).DropSockets(type, level, rng);
            item = item with { Sockets = sockets, Links = links };
        }
        if (category is "jewellery" or "corrupted_rares" or "maps")
        {
            if (RollsFor(p).Alchemy(item, rng) is not { } rare) return null;
            item = (category == "maps" ? null : WithVaalImplicits(p, type, rare, CorruptedImplicits(wave, rng), rng))
                ?? rare with { Corrupted = true };
        }
        if (category == "catalyst" && mapOwner
            && (Stats(p).GetValueOrDefault(Stat.MapUltimatumCatalystsToInscribed) > 0
                || rng.Next(100) < Stats(p).GetValueOrDefault(Stat.MapUltimatumFaridunPctChanceCatalystRewardsConvertedToNewType)))
            return CreateInscribedReward(p, level, rng);
        return item;
    }

    /// <summary>How much more life an Inscribed Ultimatum's monsters can have, by the area level it comes from: map
    /// tiers 6, 10, 13 and 16 each allow the next difficulty.</summary>
    static int MaximumTrialLife(byte level) =>
        (level - 67) switch { >= 16 => 200, >= 13 => 120, >= 10 => 70, >= 6 => 30, _ => 0 };

    static int TrialLife(ItemCatalog items, ClientRow row) =>
        row.Ints("TrialMods").Select(items.Mods.Row).OfType<ModCatalog.Mod>().SelectMany(m => m.Stats)
            .Where(s => s.Id == Stat.Of("map_monsters_life_+%")).Sum(s => s.Min);

    static ClientRow? PickInscribedReward(ClientRow[] rows, IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        int currency = stats.GetValueOrDefault(Stat.MapInscribedUltimatumRewardCurrencyItemsChancePlusPct);
        int cards = stats.GetValueOrDefault(Stat.MapInscribedUltimatumRewardDivinationCardsChancePlusPct);
        int uniques = stats.GetValueOrDefault(Stat.MapInscribedUltimatumRewardUniqueItemsChancePlusPct);
        if (currency == 0 && cards == 0 && uniques == 0) return rows[rng.Next(rows.Length)];

        // Weight the native rows, preserving their relative frequencies. Type 3 mirrors a rare.
        long Weight(ClientRow row) => Math.Max(0L, 100L + (row.Int("RewardType") switch
        {
            1 => currency, 2 => cards, 4 => uniques, _ => 0,
        }));
        long total = rows.Sum(Weight);
        if (total == 0) return null;
        long pick = rng.NextInt64(total);
        foreach (var row in rows) if ((pick -= Weight(row)) < 0) return row;
        return null;
    }

    public static Item? CreateInscribedReward(Player p, byte level, Random rng)
    {
        var items = ItemsFor(p);
        if (items.Find(UltimatumTables.ItemisedTrial) is not { Supported: true } type) return null;
        bool ruthless = LeagueFor(p).HardMode;
        var rows = ClientTables.Table("UltimatumItemisedRewards")
            .Where(r => r.Text("Id")!.StartsWith("HardMode", StringComparison.Ordinal) == ruthless
                && r.Int("RewardType") is >= 1 and <= 4 && TrialLife(items, r) <= MaximumTrialLife(level)
                && (r.Int("RewardType") != 1 || r.IntOrNull("SacrificeItem") is int key && items.Row(key) is { Supported: true }))
            .ToArray();
        if (rows.Length == 0 || UltimatumTables.PickEncounter(rng, _ => 0) is not { } encounter) return null;
        if (PickInscribedReward(rows, Stats(p), rng) is not { } row) return null;
        uint sacrifice = uint.MaxValue, result = uint.MaxValue;
        int rewardType = row.Int("RewardType");
        if (rewardType == 2)
        {
            if (DropsFor(p).Card(rng, level) is not { } card) return null;
            sacrifice = card.Type.Hash;
        }
        else if (rewardType == 4)
        {
            var catalog = UniquesFor(p);
            var drops = DropsFor(p);
            var uniques = catalog.All.Where(u => !u.EncounterOnly && drops.IsDropEligibleUnique(u, level)
                && catalog.NameWord(u) is not null && items.Find(u.BaseTypeId) is { Supported: true })
                .DistinctBy(catalog.NameWord).ToArray();
            // Only the Ruthless rows name the two rarity bands. [ESTIMATE] Group the drop
            // catalog's six unique tiers into Common, Uncommon, Rare and Mythic.
            int Band(UniqueCatalog.Definition unique) => drops.UniqueTierOf(unique.Name) switch
            {
                "T0" or "T1" => 3, "T2" => 2, "T3" => 1, _ => 0,
            };
            int band = row.Text("Id") switch
            {
                "HardModeCommonUncommon" => 0, "HardModeUncommonRare" => 1, "HardModeRareMythic" => 2, _ => -1,
            };
            // A named exchange needs both items. PickUnique's ordinary no-drop chance
            // can otherwise discard almost every Ruthless Mythic result (total weight < 1).
            UniqueCatalog.Definition? PickExchange(UniqueCatalog.Definition[] pool)
            {
                double Weight(UniqueCatalog.Definition u) => Math.Max(0, drops.UniqueWeight(u.Name));
                double pick = rng.NextDouble() * pool.Sum(Weight);
                foreach (var u in pool) if ((pick -= Weight(u)) < 0) return u;
                return null;
            }
            var inputs = band < 0 ? uniques : uniques.Where(u => Band(u) == band).ToArray();
            if (PickExchange(inputs) is not { } input) return null;
            sacrifice = catalog.NameWord(input)!.Value;
            var outputs = uniques.Where(u => catalog.NameWord(u) != sacrifice && (band < 0 || Band(u) == band + 1)).ToArray();
            if (PickExchange(outputs) is not { } output) return null;
            result = catalog.NameWord(output)!.Value;
        }
        var modifiers = new List<ushort>();
        for (int i = 0; i < Math.Clamp(level / 15, 1, 6); i++)
        {
            var offered = UltimatumTables.Offers(modifiers, rng.Next(), i, encounter.Row, new(Faridun: true));
            if (offered.Count == 0) break;
            ushort selected = offered[rng.Next(offered.Count)];
            if (UltimatumTables.Find(selected)?.Previous is int previous)
                modifiers.RemoveAll(h => UltimatumTables.Find(h)?.Row == previous);
            modifiers.Add(selected);
        }
        return ItemCatalog.Create(type) with { ItemLevel = level, UltimatumTrial = new(level, encounter.Hash,
            (ushort)row.Int("HASH16"), modifiers, (byte)rewardType, sacrifice, result) };
    }
}
